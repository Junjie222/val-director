using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using static ValorantMvm.LoaderTheme;
using Rectangle=System.Windows.Shapes.Rectangle;
using Ellipse=System.Windows.Shapes.Ellipse;
using ShapePath=System.Windows.Shapes.Path;
namespace ValorantMvm;

// Loader palette and type: near-black surfaces, off-white text, muted greys and one sparing blue accent. Frozen brushes and
// FontFamily objects only, so they are safe on the loader's own thread. Nothing here reads Application.Current.
static class LoaderTheme
{
 public const uint Ink=0x0A0C0F,Surface=0x111418,Raised=0x161A20,Well=0x0D1014,Line=0x1C2128,LineHi=0x2B323B,Text=0xECE8E1,Muted=0x8C929A,Dim=0x5B626C,Accent=0x4F8FE8,Danger=0xE5575F,White=0xFFFFFF;
 public static Color Rgb(uint v,byte a=255)=>Color.FromArgb(a,(byte)(v>>16),(byte)(v>>8),(byte)v);
 public static SolidColorBrush Solid(uint v,byte a=255){var b=new SolidColorBrush(Rgb(v,a));b.Freeze();return b;}
 public static SolidColorBrush Live(uint v,byte a=255)=>new(Rgb(v,a));
 public static readonly SolidColorBrush InkB=Solid(Ink),PanelB=Solid(Surface),RaisedB=Solid(Raised),LineB=Solid(Line),LineHiB=Solid(LineHi),TextB=Solid(Text),MutedB=Solid(Muted),DimB=Solid(Dim),AccentB=Solid(Accent),DangerB=Solid(Danger),ClearB=Solid(0,0),ContentB=Solid(0x0D1013);
 public static readonly FontFamily Display=new("Bahnschrift"),Body=new("Segoe UI"),Glyphs=new("Segoe MDL2 Assets");
}

static class Motion
{
 static IEasingFunction Frozen(EasingFunctionBase e){e.Freeze();return e;}
 public static readonly IEasingFunction Out=Frozen(new CubicEase{EasingMode=EasingMode.EaseOut}),Soft=Frozen(new QuinticEase{EasingMode=EasingMode.EaseOut}),
  In=Frozen(new CubicEase{EasingMode=EasingMode.EaseIn}),Pop=Frozen(new BackEase{EasingMode=EasingMode.EaseOut,Amplitude=0.45});
 // fps caps long-running animations (the loading bar) so the loader leaves CPU to the load it is showing.
 public static void Run(IAnimatable target,DependencyProperty property,double to,double ms,IEasingFunction? ease=null,double delay=0,double? from=null,Action? done=null,int? fps=null)
 {
  var a=new DoubleAnimation(to,new Duration(TimeSpan.FromMilliseconds(Math.Max(1,ms)))){EasingFunction=ease??Out,BeginTime=TimeSpan.FromMilliseconds(delay)};if(fps is { } rate)Timeline.SetDesiredFrameRate(a,rate);
  if(from is { } f)a.From=f;if(done is not null)a.Completed+=(_,_)=>done();target.BeginAnimation(property,a,HandoffBehavior.SnapshotAndReplace);
 }
 public static void Tint(SolidColorBrush brush,Color to,double ms=150)
 {if(brush.Color==to&&!brush.HasAnimatedProperties)return;brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(to,new Duration(TimeSpan.FromMilliseconds(ms))){EasingFunction=Out},HandoffBehavior.SnapshotAndReplace);}
}

// Uppercase, letter-spaced display text (WPF has no tracking): one GlyphRun in Bahnschrift with the given width/weight.
// The box is the cap height, so headings align exactly. With Fit, too-wide text shrinks (to half size) and then trims.
sealed class Tracked : FrameworkElement
{
 string text="",shown="";GlyphRun? run;double width,size,builtFor=-1;Brush fill;
 public Tracked(string value,double emSize,double tracking,FontWeight weight,FontStretch stretch,Brush brush)
 {text=value.ToUpper(CultureInfo.InvariantCulture);EmSize=emSize;Tracking=tracking;Weight=weight;Stretch=stretch;fill=brush;SnapsToDevicePixels=true;}
 public double EmSize {get;}
 public double Tracking {get;}
 public FontWeight Weight {get;}
 public FontStretch Stretch {get;}
 public bool Fit {get;init;}
 public string Text{get=>text;set{var v=(value??"").ToUpper(CultureInfo.InvariantCulture);if(v==text)return;text=v;run=null;builtFor=-1;InvalidateMeasure();InvalidateVisual();}}
 public Brush Fill{get=>fill;set{fill=value;InvalidateVisual();}}
 GlyphRun? Build(double available)
 {
  if(run is not null&&(!Fit||builtFor==available))return run;
  builtFor=available;size=EmSize;shown=text;run=Make();
  if(Fit&&double.IsFinite(available)&&width>available&&width>0)
  {
   size=Math.Max(EmSize*0.5,EmSize*available/width);run=Make();
   while(width>available&&shown.Length>1){shown=shown[..^(shown.EndsWith('…')?2:1)].TrimEnd()+"…";run=Make();}
  }
  return run;
 }
 GlyphRun? Make()
 {
  width=0;if(shown.Length==0)return null;
  var typeface=new Typeface(Display,FontStyles.Normal,Weight,Stretch);
  if(!typeface.TryGetGlyphTypeface(out var glyphs)&&!new Typeface(Body,FontStyles.Normal,Weight,FontStretches.Normal).TryGetGlyphTypeface(out glyphs))return null;
  var indices=new ushort[shown.Length];var advances=new double[shown.Length];
  for(var i=0;i<shown.Length;i++)
  {
   if(!glyphs.CharacterToGlyphMap.TryGetValue(shown[i],out var g))glyphs.CharacterToGlyphMap.TryGetValue('?',out g);
   indices[i]=g;advances[i]=glyphs.AdvanceWidths[g]*size+(i<shown.Length-1?Tracking*size:0);width+=advances[i];
  }
  CapHeight=glyphs.CapsHeight*size;
  return new GlyphRun(glyphs,0,false,size,(float)VisualTreeHelper.GetDpi(this).PixelsPerDip,indices,new Point(0,CapHeight),advances,null,null,null,null,null,null);
 }
 public double CapHeight {get;private set;}
 protected override Size MeasureOverride(Size available){Build(available.Width);return new(Math.Ceiling(width),Math.Ceiling(CapHeight));}
 protected override void OnRender(DrawingContext dc){if(Build(builtFor) is { } r)dc.DrawGlyphRun(fill,r);}
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){run=null;builtFor=-1;InvalidateMeasure();InvalidateVisual();}
}

// A focusable, keyboard-pressable surface; visuals come from Restyle (hover/press/focus) so every kind animates its own way.
sealed class Pressable : Border
{
 bool down,forced;
 public event Action? Click;
 public Action<Pressable>? Restyle;
 public bool Hot=>(IsMouseOver||forced)&&IsEnabled;
 public bool Down=>down;
 public Pressable()
 {
  Focusable=true;FocusVisualStyle=null;Cursor=Cursors.Hand;Background=ClearB;SnapsToDevicePixels=true;
  MouseEnter+=(_,_)=>Update();MouseLeave+=(_,_)=>Update();
  MouseLeftButtonDown+=(_,e)=>{if(!IsEnabled||Click is null)return;down=true;CaptureMouse();Update();e.Handled=true;};
  MouseLeftButtonUp+=(_,e)=>{if(!down)return;down=false;var p=e.GetPosition(this);ReleaseMouseCapture();Update();e.Handled=true;if(p.X>=0&&p.Y>=0&&p.X<=ActualWidth&&p.Y<=ActualHeight)Invoke();};
  LostMouseCapture+=(_,_)=>{if(down){down=false;Update();}};
  KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Space&&Click is not null){e.Handled=true;Invoke();}};
  GotKeyboardFocus+=(_,_)=>Update();LostKeyboardFocus+=(_,_)=>Update();
  IsEnabledChanged+=(_,_)=>{Opacity=IsEnabled?1:0.36;Cursor=IsEnabled?Cursors.Hand:Cursors.Arrow;Update();};
 }
 public void Invoke(){if(IsEnabled)Click?.Invoke();}
 internal void ForceHot(bool hot){forced=hot;Update();}
 void Update()=>Restyle?.Invoke(this);
}

// Columns of equal cards (at least MinItemWidth wide) separated by Gap; rows take their tallest card.
sealed class CardGrid : Panel
{
 public double MinItemWidth {get;set;}=220;
 public double Gap {get;set;}=18;
 (int Columns,double Item) Layout(double width){var columns=Math.Max(1,(int)((width+Gap)/(MinItemWidth+Gap)));return(columns,(width-Gap*(columns-1))/columns);}
 protected override Size MeasureOverride(Size available)
 {
  var width=double.IsInfinity(available.Width)?MinItemWidth*3+Gap*2:available.Width;var (columns,item)=Layout(width);double height=0,row=0;
  for(var i=0;i<InternalChildren.Count;i++){var c=InternalChildren[i];c.Measure(new Size(item,double.PositiveInfinity));row=Math.Max(row,c.DesiredSize.Height);if(i%columns==columns-1||i==InternalChildren.Count-1){height+=row+(i<InternalChildren.Count-1?Gap:0);row=0;}}
  return new(width,height);
 }
 protected override Size ArrangeOverride(Size final)
 {
  var (columns,item)=Layout(final.Width);double y=0;
  for(var start=0;start<InternalChildren.Count;start+=columns)
  {
   var end=Math.Min(InternalChildren.Count,start+columns);double row=0;for(var i=start;i<end;i++)row=Math.Max(row,InternalChildren[i].DesiredSize.Height);
   for(var i=start;i<end;i++)InternalChildren[i].Arrange(new Rect((i-start)*(item+Gap),y,item,row));y+=row+Gap;
  }
  return final;
 }
}
sealed class AspectBox(double ratio) : Decorator
{
 protected override Size MeasureOverride(Size available){var w=double.IsInfinity(available.Width)?320:available.Width;var size=new Size(w,w/ratio);Child?.Measure(size);return size;}
 protected override Size ArrangeOverride(Size final){var size=new Size(final.Width,final.Width/ratio);Child?.Arrange(new Rect(size));return size;}
}

// The start screen: Home (recent projects, demos), New project, Loading (real step progress) and Error. Runs on its own STA
// thread (LoaderLaunch). Implicit styles come only from this window's own dictionary: InheritanceBehavior stops resource lookup
// at the window, and every TextBlock/TextBox carries a local style so nothing is looked up in the application's resources.
sealed partial class LoaderWindow : Window
{
 public event Action<LoaderChoice>? Chosen;
 internal bool ClosingByFinish {get;private set;}
 volatile string pageName="";
 internal string PageName=>pageName;
 internal LoaderProgress? Progress=>progress;
 // CompositionTarget.Rendering callbacks on the loader thread: proof that its UI thread keeps ticking, not presented frames.
 internal long RenderTicks=>frames;
 // Whether the loader was the active window when Finish began (the revealed viewer then takes the activation over).
 internal bool WasActive {get;private set;}
 readonly Border frame;
 readonly TranslateTransform frameShift=new();
 readonly Grid host=new(){ClipToBounds=true};
 readonly Style plainText;
 readonly Style textBox;
 readonly Dictionary<string,FrameworkElement> named=new(StringComparer.Ordinal);
 readonly List<DemoInfo> manualDemos=[];
 List<DemoInfo> bundledDemos=[];
 DemoInfo? requestedDemo;
 IReadOnlyList<DemoInfo> registryDemos=[];
 bool liveRegistry;
 long requestedRegistryRevision=long.MinValue;
 IReadOnlyList<DemoInfo> actualDemos=[];
 DemoDiscovery? discovery;
 DemoInfo? selectionAnchor;
 volatile bool closed;
 string discoveryStatus="Checking VALORANT's Demos folder…";
 TextBlock? demoFolderStatus;
 StackPanel? demoPickRows;
 Pressable? newProjectCreate;
 readonly TextBlock maxGlyph;
 FrameworkElement? page;
 List<DemoInfo> demos=[];
 internal string? DiscoveryFolderOverride {get;set;}
 internal TimeSpan DiscoveryPollInterval {get;set;}=TimeSpan.FromSeconds(1);
 internal DemoInfo? SelectedDemo=>selected;
 internal string DemoStatusText=>DemoCount();
 internal string? FieldText(string name)=>named.TryGetValue(name,out var value)&&value is TextBox box?box.Text:null;
 Func<string,DemoInfo>? inspect;
 DemoInfo? selected;
 LoaderProgress? progress;
 DispatcherTimer? ticker;
 Border? recentHost,loadFill,loadTrack;
 Tracked? recentCount,demoCount,loadPercent,loadStep,loadElapsed,loadTitle;
 Pressable? createButton;
 TextBlock? loadSub,loadLast,hint,hintIcon;
 StackPanel? demoList,summary;
 TextBox? nameBox,folderBox;
 readonly List<Action> stepRows=[];
 double shownFraction;
 int shownStep=-1;
 long frames;
 bool counting;volatile bool busy;
 CancellationTokenSource? projectOpenCancel;
 Action? preparationCancel;
 int hintVersion;
 // New project's suggested name, worked out with the recent list on the thread pool (it probes the folder for free names).
 string suggestedName="Untitled film";
 public LoaderWindow()
 {
  InheritanceBehavior=InheritanceBehavior.SkipToThemeNext;
  Resources=(ResourceDictionary)XamlReader.Parse(Xaml);plainText=new Style(typeof(TextBlock));plainText.Seal();textBox=(Style)Resources[typeof(TextBox)];
  Title="Valorant Director";Width=1200;Height=740;MinWidth=980;MinHeight=640;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResize;
  Background=InkB;Foreground=TextB;FontFamily=Body;FontSize=13;UseLayoutRounding=true;SnapsToDevicePixels=true;
  WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=40,ResizeBorderThickness=new(6),GlassFrameThickness=new(0,0,0,1),CornerRadius=new(0),UseAeroCaptionButtons=false});
  maxGlyph=Glyph("\uE922",10,Live(Muted));
  var grid=new Grid();grid.RowDefinitions.Add(new(){Height=new(40)});grid.RowDefinitions.Add(new());
  grid.Children.Add(TitleBar());Grid.SetRow(host,1);grid.Children.Add(host);
  frame=new Border{Background=InkB,Child=grid,RenderTransform=frameShift};Content=frame;
  SourceInitialized+=(_,_)=>RoundCorners();StateChanged+=(_,_)=>OnState();DpiChanged+=(_,_)=>OnState();PreviewKeyDown+=OnKeys;
  OpenableFiles.AcceptDrops(this,()=>!busy&&!closed&&PageName is "home" or "new" or "error" or "play",OpenFile);
  Closed+=(_,_)=>{closed=true;projectOpenCancel?.Cancel();preparationCancel?.Invoke();discovery?.Dispose();};
 }
 const string Xaml="""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <Style TargetType="TextBox">
  <Setter Property="Foreground" Value="#ECE8E1"/><Setter Property="CaretBrush" Value="#ECE8E1"/><Setter Property="SelectionBrush" Value="#4F8FE8"/><Setter Property="SelectionOpacity" Value="0.45"/>
  <Setter Property="FontFamily" Value="Segoe UI"/><Setter Property="FontSize" Value="14.5"/><Setter Property="Height" Value="46"/><Setter Property="VerticalContentAlignment" Value="Center"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox"><Grid>
   <Border x:Name="B" Background="#0D1014" BorderBrush="#232931" BorderThickness="1" CornerRadius="2"/>
   <ScrollViewer x:Name="PART_ContentHost" Margin="15,0" VerticalAlignment="Center" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
   <Rectangle x:Name="U" Height="2" VerticalAlignment="Bottom" Fill="#4F8FE8" RenderTransformOrigin="0,0.5" IsHitTestVisible="False"><Rectangle.RenderTransform><ScaleTransform ScaleX="0"/></Rectangle.RenderTransform></Rectangle>
  </Grid><ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#38404A"/></Trigger>
   <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="Background" Value="#10141A"/>
    <Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="U" Storyboard.TargetProperty="(UIElement.RenderTransform).(ScaleTransform.ScaleX)" To="1" Duration="0:0:0.32"><DoubleAnimation.EasingFunction><QuinticEase EasingMode="EaseOut"/></DoubleAnimation.EasingFunction></DoubleAnimation></Storyboard></BeginStoryboard></Trigger.EnterActions>
    <Trigger.ExitActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="U" Storyboard.TargetProperty="(UIElement.RenderTransform).(ScaleTransform.ScaleX)" To="0" Duration="0:0:0.2"/></Storyboard></BeginStoryboard></Trigger.ExitActions>
   </Trigger>
   <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
  </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="ScrollBar"><Setter Property="Width" Value="6"/><Setter Property="MinWidth" Value="6"/><Setter Property="Background" Value="Transparent"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
  <Track x:Name="PART_Track" IsDirectionReversed="True"><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border x:Name="T" Background="#262C34" CornerRadius="3"/><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="T" Property="Background" Value="#3A424C"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track>
 </ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>
""";
 [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
 // Windows 11: rounded corners, dark frame and a hairline border matching the surfaces (ignored on older systems).
 void RoundCorners()
 {
  var handle=new WindowInteropHelper(this).Handle;int dark=1,round=2,border=0x002A231E;
  try{DwmSetWindowAttribute(handle,20,ref dark,4);DwmSetWindowAttribute(handle,33,ref round,4);DwmSetWindowAttribute(handle,34,ref border,4);}catch(Exception error)when(error is DllNotFoundException or EntryPointNotFoundException){}
 }
 [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index,uint dpi);
 // A maximized WindowChrome window overhangs its monitor by the sizing frame plus the padded border, both scaled for the window's
 // DPI (SM_CXFRAME/SM_CYFRAME + SM_CXPADDEDBORDER at that DPI, in pixels); the margin converts them to DIPs.
 internal static Thickness MaximizedInset(double dpiScale)
 {
  var dpi=(uint)Math.Round(96*dpiScale);int x,y;
  try{var pad=GetSystemMetricsForDpi(92,dpi);x=GetSystemMetricsForDpi(32,dpi)+pad;y=GetSystemMetricsForDpi(33,dpi)+pad;}
  catch(Exception error)when(error is EntryPointNotFoundException or DllNotFoundException){var t=SystemParameters.WindowResizeBorderThickness;return new(t.Left+4,t.Top+4,t.Right+4,t.Bottom+4);}
  return new(x/dpiScale,y/dpiScale,x/dpiScale,y/dpiScale);
 }
 void OnState()
 {
  var max=WindowState==WindowState.Maximized;
  frame.Margin=max?MaximizedInset(VisualTreeHelper.GetDpi(this).DpiScaleX):new Thickness(0);maxGlyph.Text=max?"\uE923":"\uE922";
 }
 // ---------- primitives ----------
 TextBlock Txt(string text,double size,Brush brush,FontWeight? weight=null,double maxWidth=double.PositiveInfinity,bool wrap=false)
 {
  var t=new TextBlock{Style=plainText,Text=text,FontFamily=Body,FontSize=size,Foreground=brush,FontWeight=weight??FontWeights.Normal,MaxWidth=maxWidth,
   TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis};
  if(double.IsFinite(maxWidth))t.HorizontalAlignment=HorizontalAlignment.Left;
  if(wrap){t.LineHeight=Math.Round(size*1.55);t.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;}
  return t;
 }
 TextBlock Glyph(string glyph,double size,Brush brush)=>new(){Style=plainText,Text=glyph,FontFamily=Glyphs,FontSize=size,Foreground=brush,VerticalAlignment=VerticalAlignment.Center};
 static Tracked Label(string text,double size,Brush brush,double tracking=0.2)=>new(text,size,tracking,FontWeights.SemiBold,FontStretches.SemiCondensed,brush);
 static Tracked Heading(string text,double size)=>new(text,size,0.012,FontWeights.Bold,FontStretches.Condensed,TextB){Fit=true};
 static Rectangle Underline(double height,Brush fill)=>new(){Height=height,Fill=fill,VerticalAlignment=VerticalAlignment.Bottom,RenderTransformOrigin=new(0,0.5),RenderTransform=new ScaleTransform(0,1),IsHitTestVisible=false};
 // Hover underline: grows from the left, leaves to the right.
 static void Slide(Rectangle line,bool on)
 {
  var scale=(ScaleTransform)line.RenderTransform;
  if(on&&scale.ScaleX<0.02)line.RenderTransformOrigin=new(0,0.5);else if(!on&&scale.ScaleX>0.98)line.RenderTransformOrigin=new(1,0.5);
  Motion.Run(scale,ScaleTransform.ScaleXProperty,on?1:0,on?300:220,on?Motion.Soft:Motion.In);
 }
 T Reg<T>(T element,string name) where T:FrameworkElement{named[name]=element;return element;}
 // Staggered list-in: each item rises 14 px and fades in, one after another.
 static FrameworkElement Rise(FrameworkElement item,double delay,double dy=14)
 {
  var shift=new TranslateTransform(0,dy);var wrapper=new Border{Child=item,RenderTransform=shift,Opacity=0};
  Motion.Run(wrapper,OpacityProperty,1,420,Motion.Out,delay);Motion.Run(shift,TranslateTransform.YProperty,0,560,Motion.Soft,delay);return wrapper;
 }
 Pressable Primary(string label,string name,string? hint=null)
 {
  var fill=Live(Text);var focus=Live(Text,0);var arrowShift=new TranslateTransform();var press=new ScaleTransform(1,1);
  var arrow=Glyph("\uE72A",13,InkB);arrow.RenderTransform=arrowShift;
  var dock=new DockPanel{Margin=new(22,0,20,0),LastChildFill=false};DockPanel.SetDock(arrow,Dock.Right);dock.Children.Add(arrow);
  if(hint is not null){var h=Label(hint,8.5,Solid(Ink,0x80),0.22);h.VerticalAlignment=VerticalAlignment.Center;h.Margin=new(0,0,14,0);DockPanel.SetDock(h,Dock.Right);dock.Children.Add(h);}
  var text=new Tracked(label,13.5,0.16,FontWeights.Bold,FontStretches.SemiCondensed,InkB){VerticalAlignment=VerticalAlignment.Center};dock.Children.Add(text);
  var p=new Pressable{Height=50,Background=fill,BorderBrush=focus,BorderThickness=new(1),CornerRadius=new(2),Child=dock,RenderTransformOrigin=new(0.5,0.5),RenderTransform=press};
  p.Restyle=s=>{Motion.Tint(fill,s.Down?Rgb(0xCFCAC2):s.Hot?Rgb(White):Rgb(Text));Motion.Run(arrowShift,TranslateTransform.XProperty,s.Hot?5:0,280,Motion.Soft);
   Motion.Tint(focus,s.IsKeyboardFocused?Rgb(Accent):Rgb(Text,0));Motion.Run(press,ScaleTransform.ScaleXProperty,s.Down?0.985:1,120);Motion.Run(press,ScaleTransform.ScaleYProperty,s.Down?0.985:1,120);};
  return Reg(p,name);
 }
 Pressable Secondary(string label,string glyph,string name,string? hint=null,double height=50)
 {
  var bg=Live(Ink,0);var border=Live(LineHi);var icon=Live(Muted);var under=Underline(2,AccentB);var press=new ScaleTransform(1,1);
  var grid=new Grid{Margin=new(18,0,18,0)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  grid.Children.Add(Glyph(glyph,14,icon));
  var text=Label(label,13,TextB,0.16);text.VerticalAlignment=VerticalAlignment.Center;text.Margin=new(14,0,0,0);Grid.SetColumn(text,1);grid.Children.Add(text);
  if(hint is not null){var h=Label(hint,8.5,DimB,0.22);h.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(h,2);grid.Children.Add(h);}
  var p=new Pressable{Height=height,Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Child=new Grid{Children={grid,under}},RenderTransformOrigin=new(0.5,0.5),RenderTransform=press};
  p.Restyle=s=>{Motion.Tint(bg,s.Down?Rgb(0x0E1115):s.Hot?Rgb(Raised):Rgb(Ink,0));Motion.Tint(border,s.IsKeyboardFocused?Rgb(Accent):s.Hot?Rgb(0x3A424C):Rgb(LineHi));
   Motion.Tint(icon,s.Hot?Rgb(Text):Rgb(Muted));Slide(under,s.Hot);Motion.Run(press,ScaleTransform.ScaleXProperty,s.Down?0.985:1,120);Motion.Run(press,ScaleTransform.ScaleYProperty,s.Down?0.985:1,120);};
  return Reg(p,name);
 }
 Pressable Link(string label,string? glyph,string name,double size=11)
 {
  var color=Live(Muted);var row=new StackPanel{Orientation=Orientation.Horizontal};
  if(glyph is not null){var g=Glyph(glyph,size+1,color);g.Margin=new(0,0,10,0);row.Children.Add(g);}
  var text=Label(label,size,color,0.22);text.VerticalAlignment=VerticalAlignment.Center;var under=Underline(1,TextB);under.Margin=new(0,0,0,-7);
  row.Children.Add(new Grid{Children={text,under},VerticalAlignment=VerticalAlignment.Center});
  var p=new Pressable{Child=row,Padding=new(0,8,0,8),HorizontalAlignment=HorizontalAlignment.Left};
  p.Restyle=s=>{var on=s.Hot||s.IsKeyboardFocused;Motion.Tint(color,on?Rgb(Text):Rgb(Muted));Slide(under,on);};
  return Reg(p,name);
 }
 FrameworkElement TitleBar()
 {
  var bar=new Grid{Background=InkB};bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});bar.ColumnDefinitions.Add(new());bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(20,0,0,0),VerticalAlignment=VerticalAlignment.Center};
  brand.Children.Add(new ShapePath{Data=Geometry.Parse("M0,12 L4.5,0 L7.5,0 L3,12 Z"),Fill=TextB,VerticalAlignment=VerticalAlignment.Center});
  brand.Children.Add(new ShapePath{Data=Geometry.Parse("M6,12 L10.5,0 L13.5,0 L9,12 Z"),Fill=AccentB,VerticalAlignment=VerticalAlignment.Center});
  var name=Label("Valorant Director",9.5,MutedB,0.3);name.Margin=new(12,0,0,0);name.VerticalAlignment=VerticalAlignment.Center;brand.Children.Add(name);bar.Children.Add(brand);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal};Grid.SetColumn(buttons,2);
  buttons.Children.Add(Chrome(Glyph("\uE921",10,Live(Muted)),()=>WindowState=WindowState.Minimized,false,"minimize"));
  buttons.Children.Add(Chrome(maxGlyph,()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,false,"maximize"));
  buttons.Children.Add(Chrome(Glyph("\uE8BB",10,Live(Muted)),Close,true,"close"));bar.Children.Add(buttons);
  var line=new Rectangle{Height=1,Fill=LineB,VerticalAlignment=VerticalAlignment.Bottom,Opacity=0.7};Grid.SetColumnSpan(line,3);bar.Children.Add(line);
  return bar;
 }
 Pressable Chrome(TextBlock glyph,Action click,bool close,string name)
 {
  var bg=Live(Ink,0);var fg=(SolidColorBrush)glyph.Foreground;glyph.HorizontalAlignment=HorizontalAlignment.Center;
  var p=new Pressable{Width=46,Height=40,Background=bg,Child=glyph,Cursor=Cursors.Arrow,Focusable=false};WindowChrome.SetIsHitTestVisibleInChrome(p,true);
  p.Restyle=s=>{Motion.Tint(bg,s.Down?(close?Rgb(0x9E2318):Rgb(0x14181D)):s.Hot?(close?Rgb(0xC42B1C):Rgb(0x1A1F25)):Rgb(Ink,0),110);Motion.Tint(fg,s.Hot?Rgb(close?White:Text):Rgb(Muted),110);};
  p.Click+=click;named["chrome-"+name]=p;return p;
 }
 // ---------- navigation ----------
 void Navigate(FrameworkElement next,string name,int direction)
 {
  var old=page;page=next;pageName=name;var shift=new TranslateTransform(direction*56,0);next.RenderTransform=shift;
  foreach(var stale in host.Children.OfType<FrameworkElement>().Where(c=>c!=old).ToList())host.Children.Remove(stale);
  host.Children.Add(next);
  if(direction==0){next.Opacity=0;Motion.Run(next,OpacityProperty,1,380);}
  else{next.Opacity=0;Motion.Run(next,OpacityProperty,1,360,Motion.Out,110);Motion.Run(shift,TranslateTransform.XProperty,0,600,Motion.Soft,60);}
  if(old is not null)
  {
   old.IsHitTestVisible=false;var oldShift=old.RenderTransform as TranslateTransform??new TranslateTransform();old.RenderTransform=oldShift;
   Motion.Run(oldShift,TranslateTransform.XProperty,-direction*36,220,Motion.In);Motion.Run(old,OpacityProperty,0,150,Motion.In,0,null,()=>host.Children.Remove(old));
  }
 }
 internal void Present()
 {
  if(NativePlacement.Offscreen){ShowActivated=false;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.Manual;Left=NativePlacement.Left;Top=NativePlacement.Top;}
  else WindowStartupLocation=WindowStartupLocation.CenterScreen;
  frame.Opacity=0;frameShift.Y=12;Show();Motion.Run(frame,OpacityProperty,1,320);Motion.Run(frameShift,TranslateTransform.YProperty,0,520,Motion.Soft);
  if(!NativePlacement.Offscreen)Activate();
 }
 void OnKeys(object sender,KeyEventArgs e)
 {
  var ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
  if(e.Key==Key.Escape&&preparationCancel is { } cancel){cancel();e.Handled=true;return;}
  if(busy)return;
  if(PageName=="home"&&ctrl&&e.Key==Key.N&&demos.Any(d=>d.Supported)){ShowNewProject(null);e.Handled=true;}
  else if(PageName=="home"&&ctrl&&e.Key==Key.O){OpenProject(null);e.Handled=true;}
  else if(PageName=="home"&&ctrl&&e.Key==Key.P){ShowPlay();e.Handled=true;}
  else if(e.Key==Key.Escape&&PageName is "new" or "error" or "play"){GoHome();e.Handled=true;}
  else if(e.Key==Key.Enter&&PageName=="play"&&Keyboard.FocusedElement is null or LoaderWindow){StartPlay();e.Handled=true;}
  else if(e.Key==Key.Enter&&PageName=="new"&&Keyboard.FocusedElement is TextBox or null or LoaderWindow){Create();e.Handled=true;}
 }
 static bool Same(string a,string b){try{return string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);}catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return false;}}
 internal void SetDemos(List<DemoInfo> list,Func<string,DemoInfo> inspector,bool navigate,DemoInfo? requested=null)
 {
  bundledDemos=list;requestedDemo=requested;liveRegistry=inspector==(Func<string,DemoInfo>)StudioLauncher.Inspect;registryDemos=liveRegistry?list:[];requestedRegistryRevision=long.MinValue;
  var restart=discovery is null||inspect!=inspector;inspect=inspector;RefreshDemoList();
  if(restart)
  {
   discovery?.Dispose();var folder=DiscoveryFolderOverride??DemoDiscovery.DefaultFolder;
   var worker=liveRegistry?StudioLauncher.WatchInstalledDemos(folder,DiscoveryPollInterval,()=>!closed&&!busy&&PageName is "home" or "new"):
    new DemoDiscovery(folder,inspector,DiscoveryPollInterval,()=>AutomaticReplayImport.Revision);discovery=worker;
   worker.Changed+=snapshot=>
   {
    if(Dispatcher.HasShutdownStarted)return;
    _=Dispatcher.BeginInvoke(()=>{if(closed||discovery!=worker)return;actualDemos=snapshot.Demos;discoveryStatus=snapshot.Status;RequestRegistryCards(worker);if(!busy)RefreshDemoList();});
   };
   worker.Start();
  }
  if(discovery is { } current)RequestRegistryCards(current);
  if(navigate&&PageName!="error"){GoHome();if(LoaderLaunch.TakePlayRequest() is { } play)ShowPlay(play);}
 }
 void RequestRegistryCards(DemoDiscovery worker)
 {
  if(!liveRegistry||closed||discovery!=worker)return;var revision=AutomaticReplayImport.Revision;
  if(requestedRegistryRevision==revision)return;requestedRegistryRevision=revision;_=RefreshRegistryCardsAsync(worker,revision);
 }
 async Task RefreshRegistryCardsAsync(DemoDiscovery worker,long revision)
 {
  // A cached pack may become accepted while the real Demos folder is empty. Read the current
  // registry off the loader thread, then update only the rows/summary of the existing page.
  List<DemoInfo>? cards=null;
  for(var attempt=0;attempt<3;attempt++)
  {
   try{cards=await Task.Run(StudioLauncher.Cards).ConfigureAwait(false);break;}
   catch(Exception error)when(error is not OutOfMemoryException){if(attempt<2)await Task.Delay(500).ConfigureAwait(false);}
  }
  if(Dispatcher.HasShutdownStarted)return;
  _=Dispatcher.BeginInvoke(()=>
  {
   if(closed||discovery!=worker||!liveRegistry)return;
   if(revision!=AutomaticReplayImport.Revision){RequestRegistryCards(worker);return;}
   if(cards is not null)registryDemos=cards;else requestedRegistryRevision=long.MinValue;
   if(!busy)RefreshDemoList();
  });
 }
 void RefreshDemoList()
 {
  // Manually browsed files outside the watched directory persist; entries inside it follow the live folder snapshot.
  var folder=DiscoveryFolderOverride??DemoDiscovery.DefaultFolder;
  DemoInfo RefreshAlias(DemoInfo demo)=>liveRegistry?StudioLauncher.RefreshInstalledAlias(demo):AutomaticReplayImport.Update(demo);
  var manual=manualDemos.Where(d=>!Same(Path.GetDirectoryName(d.Path)??"",folder)||actualDemos.Any(a=>Same(a.Path,d.Path))).Select(RefreshAlias);
  // The live registry replaces its initial snapshot. A replay passed on the command line has its own row.
  var bundled=liveRegistry?DemoDiscovery.CurrentRegistryCards(registryDemos,AutomaticReplayImport.IsCached,AutomaticReplayImport.IsCurrentRunAcceptedSha):bundledDemos;
  if(requestedDemo is { } requested)
  {
   var updated=RefreshAlias(requested);
   var duplicate=bundled.Any(card=>Same(card.Path,updated.Path)||updated.Sha256 is {Length:>0} sha&&string.Equals(card.Sha256,sha,StringComparison.OrdinalIgnoreCase));
   if(!duplicate)bundled=DemoDiscovery.CurrentRegistryCards([updated],AutomaticReplayImport.IsCached,AutomaticReplayImport.IsCurrentRunAcceptedSha).Concat(bundled);
  }
  demos=DemoDiscovery.Merge(actualDemos,manual,bundled);var anchor=selectionAnchor??selected;
  if(PageName=="new"&&anchor is not null)
   selected=anchor.Sha256 is {Length:>0} expectedSha?demos.FirstOrDefault(d=>string.Equals(d.Sha256,expectedSha,StringComparison.OrdinalIgnoreCase)):demos.FirstOrDefault(d=>Same(d.Path,anchor.Path));
  else selected=DemoDiscovery.Select(demos,anchor);
  selectionAnchor??=selected;
  if(PageName=="home")FillDemos(null,false);
  else if(PageName=="new"){FillDemoRows();FillSummary();if(newProjectCreate is not null)newProjectCreate.IsEnabled=selected?.Supported==true;}
 }
 void GoHome(){if(busy)return;preparationCancel=null;ticker?.Stop();Navigate(BuildHome(),"home",PageName is "" or "loading"?0:-1);}
 void Choose(LoaderChoice choice,string title,string? subtitle){Chosen?.Invoke(choice);ShowLoading(title,subtitle,LoaderLaunch.DefaultSteps,InitProfile.Seconds);}
 // ---------- home ----------
 FrameworkElement BuildHome()
 {
  named.Clear();var root=new Grid();root.ColumnDefinitions.Add(new(){Width=new(360)});root.ColumnDefinitions.Add(new(){Width=new(1)});root.ColumnDefinitions.Add(new());
  var rail=new Grid{Background=InkB,ClipToBounds=true};
  rail.Children.Add(Slashes(HorizontalAlignment.Left));
  var stack=new StackPanel{Margin=new(48,46,44,0)};
  stack.Children.Add(Rise(new Rectangle{Width=28,Height=2,Fill=AccentB,HorizontalAlignment=HorizontalAlignment.Left},0,0));
  var over=Label("Valorant",12.5,MutedB,0.38);over.Margin=new(0,24,0,0);stack.Children.Add(Rise(over,40,10));
  var movie=Heading("Director",76);movie.Margin=new(0,18,0,0);stack.Children.Add(Rise(movie,80,18));
  var about=Txt("Frame cinematic camera paths over your own replays. Everything stays on this PC.",14,MutedB,null,262,true);about.Margin=new(0,26,0,0);stack.Children.Add(Rise(about,180,10));
  var actions=new StackPanel{Margin=new(0,40,0,0),Width=264,HorizontalAlignment=HorizontalAlignment.Left};
  var create=Primary("New project","new-project","Ctrl+N");create.Click+=()=>ShowNewProject(null);create.IsEnabled=demos.Any(d=>d.Supported);createButton=create;create.ToolTip="Needs a demo that is ready";ToolTipService.SetShowOnDisabled(create,true);
  var play=Secondary("Play yourself","\uE7FC","play-yourself","Ctrl+P");play.Click+=()=>ShowPlay();play.Margin=new(0,10,0,0);
  var open=Secondary("Open project","\uE8E5","open-project","Ctrl+O");open.Click+=()=>OpenProject(null);open.Margin=new(0,10,0,0);
  var browse=Secondary("Browse demo","\uE8B7","browse-demo");browse.Click+=BrowseDemo;browse.Margin=new(0,10,0,0);
  var maps=Secondary("Prepare map","\uE707","prepare-map");maps.Click+=()=>new MapPreparationWindow(this).ShowDialog();maps.Margin=new(0,10,0,0);
  actions.Children.Add(Rise(create,240));actions.Children.Add(Rise(play,280));actions.Children.Add(Rise(open,320));actions.Children.Add(Rise(browse,360));actions.Children.Add(Rise(maps,400));stack.Children.Add(actions);rail.Children.Add(stack);
  var foot=Label("Offline  ·  local files only  ·  "+AppVersion.Text,9,DimB,0.24);foot.Margin=new(48,0,0,30);foot.VerticalAlignment=VerticalAlignment.Bottom;foot.HorizontalAlignment=HorizontalAlignment.Left;rail.Children.Add(foot);
  root.Children.Add(rail);
  var divider=new Rectangle{Fill=LineB};Grid.SetColumn(divider,1);root.Children.Add(divider);
  var content=new StackPanel{Margin=new(44,40,40,40)};
  var setup=Link("Setup","\uE713","setup",12);setup.Click+=()=>new SetupWindow(this).ShowDialog();var updates=Link("Updates","\uE896","updates",12);updates.Click+=()=>CrashReporter.OpenReport(AppVersion.ReleasesPage);updates.Margin=new(0,0,24,0);updates.ToolTip="Open the download page in your browser";var corner=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,0,0,10)};corner.Children.Add(updates);corner.Children.Add(setup);content.Children.Add(corner);
  noticeHost=new Border();content.Children.Add(noticeHost);NoticesLoading=FillNoticesAsync(noticeHost);
  content.Children.Add(Rise(Section("01","Recent projects",out recentCount),120,8));
  recentHost=new Border{MinHeight=168};content.Children.Add(recentHost);_=LoadRecentsAsync(recentHost,true);
  var demoHeader=Section("02","Demos",out demoCount);demoHeader.Margin=new(0,20,0,18);content.Children.Add(Rise(demoHeader,200,8));
  demoFolderStatus=Txt(discoveryStatus,12,DimB,null,double.PositiveInfinity,true);demoFolderStatus.Margin=new(0,-8,0,14);content.Children.Add(demoFolderStatus);
  demoList=new StackPanel();content.Children.Add(demoList);FillDemos(null);
  homeTakesHost=new Border{Margin=new(0,20,0,0)};content.Children.Add(homeTakesHost);LoadTakes(homeTakesHost,true);
  var scroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=ContentB,Focusable=false};
  Grid.SetColumn(scroll,2);root.Children.Add(scroll);
  return root;
 }
 string DemoCount()=>DemoInfo.Count(demos);
 // The faint diagonal "cut" shapes behind the rail, Loading and Error pages.
 static FrameworkElement Slashes(HorizontalAlignment side,double opacity=1)
 {
  // Faded toward the top so the shapes dissolve instead of ending on a hard horizontal edge.
  var art=new Canvas{IsHitTestVisible=false,Width=360,Height=420,VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=side,Opacity=opacity,
   OpacityMask=Frozen(new LinearGradientBrush(new GradientStopCollection{new GradientStop(Rgb(White,0),0.08),new GradientStop(Rgb(White,0xFF),0.62)},90))};
  art.Children.Add(new ShapePath{Data=Geometry.Parse("M-60,420 L150,40 L250,40 L40,420 Z"),Fill=Solid(0x0E1115)});
  art.Children.Add(new ShapePath{Data=Geometry.Parse("M70,420 L280,40 L292,40 L82,420 Z"),Fill=Solid(0x11151A)});
  art.Children.Add(new ShapePath{Data=Geometry.Parse("M118,420 L328,40 L331,40 L121,420 Z"),Fill=Solid(Accent,0x30)});
  return art;
 }
 FrameworkElement Section(string number,string title,out Tracked right)
 {
  var stack=new StackPanel{Margin=new(0,0,0,18)};var dock=new DockPanel{LastChildFill=false};
  var n=new Tracked(number,11,0.16,FontWeights.Bold,FontStretches.Normal,AccentB){VerticalAlignment=VerticalAlignment.Bottom};dock.Children.Add(n);
  var t=new Tracked(title,13,0.24,FontWeights.Bold,FontStretches.SemiCondensed,TextB){Margin=new(14,0,0,0),VerticalAlignment=VerticalAlignment.Bottom};dock.Children.Add(t);
  right=Label("",9,DimB,0.22);right.VerticalAlignment=VerticalAlignment.Bottom;DockPanel.SetDock(right,Dock.Right);dock.Children.Insert(0,right);
  stack.Children.Add(dock);
  stack.Children.Add(new Grid{Margin=new(0,13,0,0),Children={new Rectangle{Height=1,Fill=LineB},new Rectangle{Height=1,Width=30,Fill=AccentB,HorizontalAlignment=HorizontalAlignment.Left}}});
  return stack;
 }
 FrameworkElement Empty(string glyph,string title,string text)
 {
  var grid=new Grid{Height=168,Margin=new(0,0,0,6)};
  grid.Children.Add(new Rectangle{Stroke=LineHiB,StrokeThickness=1,StrokeDashArray=[4,4],RadiusX=2,RadiusY=2,SnapsToDevicePixels=true});
  var stack=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
  var g=Glyph(glyph,22,DimB);g.HorizontalAlignment=HorizontalAlignment.Center;stack.Children.Add(g);
  var t=Label(title,12.5,TextB,0.22);t.HorizontalAlignment=HorizontalAlignment.Center;t.Margin=new(0,16,0,0);stack.Children.Add(t);
  var b=Txt(text,12.5,MutedB,null,420,true);b.TextAlignment=TextAlignment.Center;b.HorizontalAlignment=HorizontalAlignment.Center;b.Margin=new(0,10,0,0);stack.Children.Add(b);
  grid.Children.Add(stack);return grid;
 }
 // ---------- notices: the last session's crash and the startup checks ----------
 // Above Recent projects, only when there is something to say: "Last session closed unexpectedly" (Open report, Copy details, Open
 // recovered copy, dismiss; offered once: shown = marked seen) and each startup issue (OpenGL in red, warnings in amber). A passing
 // PC with no crash shows nothing and the area takes no space. Startup issues arrive when their checks finish (CrashReporter, StartupChecks).
 Border? noticeHost;readonly List<string> noticeIds=[];readonly Dictionary<string,string> noticeTexts=new(StringComparer.Ordinal);
 internal Task? NoticesLoading {get;private set;}
 internal IReadOnlyList<string> NoticeIds=>noticeIds;
 internal string? NoticeText(string id)=>noticeTexts.TryGetValue(id,out var t)?t:null;
 internal double NoticeHostHeight{get{noticeHost?.UpdateLayout();return noticeHost?.ActualHeight??0;}}
 async Task FillNoticesAsync(Border target,bool animate=true)
 {
  IReadOnlyList<StartupIssue> issues;try{issues=await StartupChecks.Issues;}catch(Exception){issues=[];}
  var checkpointStore=ProjectCheckpoints.ForApplication();
  var recovered=checkpointStore is null?Array.Empty<CheckpointSummary>():await Task.Run(()=>checkpointStore.Discover().ToArray());
  await Dispatcher.Yield(DispatcherPriority.Normal);// after Navigate has made this page current
  if(closed||noticeHost!=target||PageName!="home")return;
  foreach(var key in named.Keys.Where(k=>k.StartsWith("crash-",StringComparison.Ordinal)||k.StartsWith("startup-",StringComparison.Ordinal)||k.StartsWith("checkpoint-",StringComparison.Ordinal)).ToList())named.Remove(key);
  noticeIds.Clear();noticeTexts.Clear();var stack=new StackPanel{Margin=new(0,0,0,28)};var delay=60.0;
  foreach(var checkpoint in recovered)
  {
   var id="checkpoint-"+Path.GetFileNameWithoutExtension(checkpoint.FilePath);
   var when=checkpoint.CapturedUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm",CultureInfo.InvariantCulture);
   var body=$"{checkpoint.Name} · {when}. Open a separate recovered project to keep these unsaved changes. The original is preserved.";
   var open=Link("Open recovered copy",null,id+"-open");var discard=Link("Discard checkpoint",null,id+"-discard");
   open.Click+=()=>_=RecoverCheckpointAsync(checkpointStore!,checkpoint,open,discard);
   discard.Click+=()=>_=DiscardCheckpointAsync(checkpointStore!,checkpoint,open,discard);
   var card=Notice(id,"Unsaved project checkpoint",body,0xE0A84F,"\uE8A5",[open,discard]);stack.Children.Add(animate?Rise(card,delay,8):card);delay+=50;
  }
  if(CrashReporter.Previous is { } crash)
  {
   var when=crash.TimeUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm",CultureInfo.InvariantCulture);
   var body=$"{when} · {crash.Summary}. "+(crash.RecoveryPath is null?"":"Unsaved changes were kept in a recovered copy. ")+"A report was saved on this PC.";
   var links=new List<Pressable>{Link("Open report","","crash-open-report"),Link("Copy details","","crash-copy-details")};
   links[0].Click+=()=>CrashReporter.OpenReport(crash.ReportPath);links[1].Click+=()=>CrashReporter.Copy(crash.Text);
   if(crash.RecoveryPath is { } recovery){var open=Link("Open recovered copy","","crash-open-recovery");open.Click+=()=>_=OpenProjectAsync(recovery);links.Add(open);}
   var dismiss=Link("Dismiss",null,"crash-dismiss");dismiss.Click+=()=>{CrashReporter.Previous=null;if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host,false);};links.Add(dismiss);
   var card=Notice("crash","Last session closed unexpectedly",body,Danger,"",links);stack.Children.Add(animate?Rise(card,delay,8):card);delay+=50;
   CrashReporter.MarkSeen(crash);
  }
  foreach(var issue in issues)
  {
   var links=new List<Pressable>();
   if(issue.Id=="ffmpeg"){var locate=Link("Locate ffmpeg",null,"startup-ffmpeg-locate");locate.Click+=async()=>{if(await FfmpegLocator.AskAsync(this) is not { } answer||closed)return;if(answer.Found){StartupChecks.Settle("ffmpeg");if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host,false);}else ShowError(answer.Text);};links.Add(locate);}
   if(issue.Id=="card"&&Environment.ProcessPath is { } exe)
   {
    var prefer=Link("Use the faster card",null,"startup-card-prefer");
    prefer.Click+=()=>{try{PcChecks.PreferFastCard(exe);StartupChecks.Settle("card");if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host,false);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){ShowError("Windows did not save the choice. "+error.Message);}};links.Add(prefer);
   }
   var card=Notice(issue.Id,issue.Title,issue.Text,issue.Blocking?Danger:0xE0A84F,issue.Blocking?"":"",links);stack.Children.Add(animate?Rise(card,delay,8):card);delay+=50;
  }
  target.Child=stack.Children.Count==0?null:stack;
 }
 async Task RecoverCheckpointAsync(ProjectCheckpoints checkpoints,CheckpointSummary summary,Pressable open,Pressable discard)
 {
  open.IsEnabled=discard.IsEnabled=false;
  try
  {
   var path=await Task.Run(()=>checkpoints.Recover(summary));
   if(closed)return;
   await OpenProjectAsync(path);
  }
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){ShowError("The checkpoint is still available. "+e.Message,Details(e));}
  finally{open.IsEnabled=discard.IsEnabled=true;}
 }
 async Task DiscardCheckpointAsync(ProjectCheckpoints checkpoints,CheckpointSummary summary,Pressable open,Pressable discard)
 {
  open.IsEnabled=discard.IsEnabled=false;
  try{await Task.Run(()=>checkpoints.Discard(summary));if(!closed&&noticeHost is { } host)await (NoticesLoading=FillNoticesAsync(host,false));}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){ShowError("The checkpoint could not be discarded. "+e.Message,Details(e));}
  finally{open.IsEnabled=discard.IsEnabled=true;}
 }
 FrameworkElement Notice(string id,string title,string body,uint tone,string glyph,IReadOnlyList<Pressable> links)
 {
  noticeIds.Add(id);noticeTexts[id]=title+Environment.NewLine+body;
  var grid=new Grid{Margin=new(20,16,20,links.Count>0?8:16)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());
  var icon=Glyph(glyph,16,Solid(tone));icon.VerticalAlignment=VerticalAlignment.Top;icon.Margin=new(0,2,16,0);grid.Children.Add(icon);
  var text=new StackPanel();Grid.SetColumn(text,1);grid.Children.Add(text);
  text.Children.Add(Txt(title,14.5,TextB,FontWeights.SemiBold));
  var b=Txt(body,12.5,MutedB,null,double.PositiveInfinity,true);b.Margin=new(0,5,0,0);text.Children.Add(b);
  if(links.Count>0){var row=new WrapPanel{Margin=new(0,4,0,0)};foreach(var l in links){l.Margin=new(0,0,26,0);row.Children.Add(l);}text.Children.Add(row);}
  var card=new Grid{Margin=new(0,0,0,10)};card.Children.Add(new Border{Background=PanelB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(2)});
  card.Children.Add(new Rectangle{Width=2,Fill=Solid(tone),HorizontalAlignment=HorizontalAlignment.Left});card.Children.Add(grid);
  return Reg(card,(id=="crash"?"crash-":"startup-")+(id=="crash"?"notice":id));
 }
 // The recent list is read (and pruned) off the UI thread: File.Exists on a slow or offline share must never freeze the screen.
 internal Task? RecentsLoading {get;private set;}
 Task LoadRecentsAsync(Border target,bool animate)
 {
  var store=LoaderLaunch.Store;
  async Task Run()
  {
   IReadOnlyList<RecentProject> list;string? suggestion=null;
   try{(list,suggestion)=await Task.Run(()=>(store.Recent(),(string?)store.SuggestName()));}catch(Exception error)when(error is IOException or UnauthorizedAccessException){list=[];}
   if(suggestion is not null)suggestedName=suggestion;
   if(recentHost==target)FillRecents(list,animate);
  }
  return RecentsLoading=Run();
 }
 internal IReadOnlyList<RecentProject> RecentShown {get;private set;}=[];
 void FillRecents(IReadOnlyList<RecentProject> recents,bool animate)
 {
  if(recentHost is null||recentCount is null)return;RecentShown=recents;
  recentCount.Text=recents.Count==0?"":recents.Count==1?"1 project":$"{recents.Count} projects";
  if(recents.Count==0){recentHost.Child=animate?Rise(EmptyRecents(),180):EmptyRecents();return;}
  var grid=new CardGrid{MinItemWidth=210,Gap=18};
  for(var i=0;i<recents.Count;i++){var card=RecentCard(recents[i],i);grid.Children.Add(animate?Rise(card,170+i*55):card);}
  recentHost.Child=grid;
 }
 FrameworkElement EmptyRecents()=>Empty("\uE8B2","No projects yet","A project starts from a demo below. The map it was played on has to be prepared first. Projects are saved in Documents\\VALORANT Movie Maker\\Projects.");
 string DemoTitle(string path)=>demos.FirstOrDefault(d=>Same(d.Path,path))?.Title??(string.IsNullOrEmpty(path)?"Unknown demo":Path.GetFileName(path));
 static string Ago(DateTimeOffset time)
 {
  var d=DateTimeOffset.UtcNow-time;if(d.TotalMinutes<1)return "just now";if(d.TotalMinutes<60)return $"{(int)d.TotalMinutes} min ago";
  if(d.TotalHours<24)return $"{(int)d.TotalHours} h ago";if(d.TotalDays<2)return "yesterday";if(d.TotalDays<7)return $"{(int)d.TotalDays} days ago";
  return time.ToLocalTime().ToString("d MMM yyyy",CultureInfo.InvariantCulture);
 }
 FrameworkElement Thumbnail(string path,out ScaleTransform zoom)
 {
  zoom=new ScaleTransform(1,1);
  var art=new Grid{RenderTransformOrigin=new(0.5,0.5),RenderTransform=zoom};
  art.Children.Add(new Rectangle{Fill=Frozen(new LinearGradientBrush(Rgb(0x171C23),Rgb(0x0C0F12),new Point(0,0),new Point(1,1)))});
  var lines=new DrawingBrush(new GeometryDrawing(null,new Pen(Solid(0xFFFFFF,0x07),1),Geometry.Parse("M0,16 L16,0"))){TileMode=TileMode.Tile,Viewport=new Rect(0,0,16,16),ViewportUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,16,16),ViewboxUnits=BrushMappingMode.Absolute};lines.Freeze();
  art.Children.Add(new Rectangle{Fill=lines});
  var camera=Glyph("\uE722",22,DimB);camera.HorizontalAlignment=HorizontalAlignment.Center;art.Children.Add(camera);
  var image=new Image{Stretch=Stretch.UniformToFill,Opacity=0};RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);art.Children.Add(image);
  _=LoadImageAsync(image,path);
  return art;
 }
 static Brush Frozen(Brush brush){brush.Freeze();return brush;}
 static async Task LoadImageAsync(Image image,string path)
 {
  try
  {
   // Existence is checked off the UI thread too (a project on a slow share must not stall the cards).
   var bitmap=await Task.Run(()=>{if(!File.Exists(path))return null;using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=640;b.StreamSource=stream;b.EndInit();b.Freeze();return b;});
   if(bitmap is null)return;image.Source=bitmap;Motion.Run(image,OpacityProperty,1,380);
  }
  catch(Exception error)when(error is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException){}
 }
 Pressable RecentCard(RecentProject recent,int index)
 {
  var border=Live(Line);var lift=new TranslateTransform();
  var card=new Pressable{Background=PanelB,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),RenderTransform=lift};
  var stack=new StackPanel();var thumb=new Grid{ClipToBounds=true};
  thumb.Children.Add(Thumbnail(recent.ThumbnailPath,out var zoom));
  thumb.Children.Add(new Rectangle{IsHitTestVisible=false,Fill=Frozen(new LinearGradientBrush(new GradientStopCollection{new GradientStop(Rgb(Ink,0),0.45),new GradientStop(Rgb(Ink,0xD0),1)},90))});
  var chip=Label(recent.Campaths==1?"1 campath":$"{recent.Campaths} campaths",9,TextB,0.2);chip.Margin=new(14,0,0,12);chip.VerticalAlignment=VerticalAlignment.Bottom;chip.HorizontalAlignment=HorizontalAlignment.Left;thumb.Children.Add(chip);
  // A recovery copy (written when a save failed) is opened like any project, but must never pass for the original.
  if(recent.IsRecovery)thumb.Children.Add(new Border{Background=Solid(Ink,0xD8),BorderBrush=Solid(Danger,0x90),BorderThickness=new(1),CornerRadius=new(2),Padding=new(8,5,8,5),Margin=new(10,10,0,0),
   HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=Label("Recovered copy",8.5,TextB,0.22)});
  var removeBg=Live(Ink,0xB0);var remove=new Pressable{Width=28,Height=28,Background=removeBg,CornerRadius=new(2),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new(0,8,8,0),Opacity=0,Child=new Grid{Children={Glyph("\uE711",9,TextB)}}};
  ((TextBlock)((Grid)remove.Child).Children[0]).HorizontalAlignment=HorizontalAlignment.Center;
  remove.Restyle=s=>Motion.Tint(removeBg,s.Hot?Rgb(0x1A1F25,0xF0):Rgb(Ink,0xB0),120);remove.Click+=()=>RemoveRecent(recent,card);thumb.Children.Add(Reg(remove,"recent-remove-"+index));
  var under=Underline(2,AccentB);thumb.Children.Add(under);
  stack.Children.Add(new AspectBox(16/9.0){Child=thumb});
  var info=new StackPanel{Margin=new(16,14,16,16)};
  info.Children.Add(Txt(recent.Name,14.5,TextB,FontWeights.SemiBold));
  var demo=Txt(recent.IsRecovery?Path.GetFileName(recent.Path):DemoTitle(recent.DemoPath),12,MutedB);demo.Margin=new(0,3,0,0);info.Children.Add(demo);
  var edited=Label("Edited "+Ago(recent.ModifiedUtc),8.5,DimB,0.2);edited.Margin=new(0,13,0,0);edited.HorizontalAlignment=HorizontalAlignment.Left;info.Children.Add(edited);
  stack.Children.Add(info);card.Child=stack;
  card.Restyle=s=>{Motion.Run(lift,TranslateTransform.YProperty,s.Hot?-3:0,300,Motion.Soft);Motion.Tint(border,s.IsKeyboardFocused?Rgb(Accent):s.Hot?Rgb(0x343B45):Rgb(Line),180);
   Motion.Run(zoom,ScaleTransform.ScaleXProperty,s.Hot?1.045:1,700,Motion.Soft);Motion.Run(zoom,ScaleTransform.ScaleYProperty,s.Hot?1.045:1,700,Motion.Soft);Slide(under,s.Hot);Motion.Run(remove,OpacityProperty,s.Hot?1:0,160);};
  card.Click+=()=>_=OpenProjectAsync(recent.Path);return Reg(card,"recent-"+index);
 }
 void RemoveRecent(RecentProject recent,Pressable card)
 {
  var store=LoaderLaunch.Store;var forget=Task.Run(()=>{try{store.Forget(recent.Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}});
  card.IsHitTestVisible=false;Motion.Run(card,OpacityProperty,0,220,Motion.In,0,null,async()=>{await forget;if(recentHost is { } host)await LoadRecentsAsync(host,false);});
 }
 // What a replay still needs, in the words a player knows: the preparation names maps by their folder in the game files.
 internal static (string? Text,(string Name,string Package)? Map) Needs(DemoInfo demo)
 {
  if(demo.PreparationState is not (ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets))return(null,null);
  if(demo.PreparationState==ReplayPreparationState.NeedsAgentAssets)
  {
   // A match is read only once there are agents and guns to show it with; then the message has no names yet.
   if(demo.UnsupportedReason?.Contains(':')!=true)return("No agents and guns are prepared on this PC yet, so this match was not read. Prepare this match makes them in one run, and the match is read after that.",(MapPreparationPlan.CharactersName,MapPreparationPlan.Characters));
   var codes=(demo.UnsupportedReason??"").Split(':')[^1].Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
   var names=codes.Select(AgentDisplayNames.Name);
   return("The match is read. The models of these agents are not on this PC yet: "+string.Join(", ",names)+". Prepare this match makes all agents and guns in one run.",(MapPreparationPlan.CharactersName,MapPreparationPlan.Characters));
  }
  var words=(demo.UnsupportedReason??"").Split([' ','.',',',';',':'],StringSplitOptions.RemoveEmptyEntries);
  foreach(var map in MapPreparationPlan.Maps)if(words.Contains(map.Package[(map.Package.LastIndexOf('/')+1)..],StringComparer.OrdinalIgnoreCase))return($"The match is read. It was played on {map.Name}, which has to be prepared once from your game.",map);
  return("The match is read. Its map has to be prepared once from your game.",null);
 }
 Pressable DemoCard(DemoInfo demo,int index,string? badgeOverride=null)
 {
  var ok=demo.Supported&&badgeOverride is null;var isSelected=ok&&selected==demo;var bg=Live(Surface);var border=Live(isSelected?Accent:Line,isSelected?(byte)0x70:(byte)0xFF);
  var card=new Pressable{Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Margin=new(0,0,0,12),Cursor=ok?Cursors.Hand:Cursors.Arrow,Focusable=ok};
  var grid=new Grid{Margin=new(20,18,20,18)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var icon=new Border{Width=56,Height=56,Background=RaisedB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(2),VerticalAlignment=VerticalAlignment.Top,Child=Glyph("\uE714",21,ok?TextB:DimB)};
  ((TextBlock)icon.Child).HorizontalAlignment=HorizontalAlignment.Center;grid.Children.Add(icon);
  var middle=new StackPanel{Margin=new(18,1,18,0)};Grid.SetColumn(middle,1);
  middle.Children.Add(Txt(demo.Title,15.5,ok?TextB:MutedB,FontWeights.SemiBold));
  var sub=Txt(demo.Subtitle,12.5,MutedB);sub.Margin=new(0,3,0,0);middle.Children.Add(sub);
  if(demo.Facts.Count>0)
  {
   var facts=new WrapPanel{Margin=new(0,14,0,0)};
   foreach(var (label,value) in demo.Facts){var f=new StackPanel{Margin=new(0,0,28,4)};var l=Label(label,8.5,DimB,0.22);l.HorizontalAlignment=HorizontalAlignment.Left;f.Children.Add(l);var v=Txt(value,13,ok?TextB:MutedB);v.Margin=new(0,6,0,0);f.Children.Add(v);facts.Children.Add(f);}
   middle.Children.Add(facts);
  }
  if(!demo.Supported&&badgeOverride is null)
  {
   var why=new DockPanel{Margin=new(0,12,0,0)};var g=Glyph("\uE7BA",12,MutedB);g.Margin=new(0,2,9,0);g.VerticalAlignment=VerticalAlignment.Top;why.Children.Add(g);
   why.Children.Add(Txt(Needs(demo).Text??demo.UnsupportedReason??"This demo cannot be loaded by this build.",12.5,MutedB,null,double.PositiveInfinity,true));middle.Children.Add(why);
  }
  if(ok&&demo.Note is { } note)
  {
   var line=new DockPanel{Margin=new(0,12,0,0)};var g=Glyph("\uE946",12,MutedB);g.Margin=new(0,2,9,0);g.VerticalAlignment=VerticalAlignment.Top;line.Children.Add(g);
   line.Children.Add(Txt(note,12.5,MutedB,null,double.PositiveInfinity,true));middle.Children.Add(line);
  }
  if(ok&&demo.Layers.Count>0)
  {
   var layers=new WrapPanel{Margin=new(0,12,0,0)};
   foreach(var (label,present) in demo.Layers){var mark=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,18,4),ToolTip=present?null:"Not recorded or not prepared for this replay"};var g=Glyph(present?"\uE73E":"\uE738",10,present?AccentB:DimB);g.Margin=new(0,1,7,0);mark.Children.Add(g);mark.Children.Add(Txt(label,12,present?MutedB:DimB));layers.Children.Add(mark);}
   middle.Children.Add(layers);
  }
  grid.Children.Add(middle);
  var right=new StackPanel{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};Grid.SetColumn(right,2);grid.Children.Add(right);
  var badgeText=Label(badgeOverride??(demo.InspectionPending?"Checking":ok?"Ready":demo.PreparationState is { } state?AutomaticReplayImport.Badge(state):"Not supported yet"),8.5,ok?AccentB:MutedB,0.24);
  right.Children.Add(new Border{BorderBrush=ok?Solid(Accent,0x66):LineHiB,BorderThickness=new(1),CornerRadius=new(2),Padding=new(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Right,Child=badgeText});
  if(demo.PreparationState is { } preparation)
  {
   if(!ok&&preparation is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets)
   {
    var prepare=Link("Prepare this match","\uE707","prepare-map-"+index);prepare.Margin=new(0,10,0,0);prepare.Click+=()=>new MatchPreparationWindow(this,demo).ShowDialog();right.Children.Add(prepare);
   }
   if(!ok)
   {
   var terminal=preparation is ReplayPreparationState.Failed or ReplayPreparationState.Cancelled or ReplayPreparationState.UnsupportedVersion or ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets;
   var action=Link(terminal?"Retry":"Cancel",null,"prepare-"+index);action.Margin=new(0,10,0,0);
   action.Click+=()=>{if(terminal)AutomaticReplayImport.Retry(demo.Path);else AutomaticReplayImport.Cancel(demo.Path);};right.Children.Add(action);
   }
   var details=Link("Copy details",null,"prepare-details-"+index);details.Click+=()=>{try{Clipboard.SetText(AutomaticReplayImport.Details(demo.Path));}catch(System.Runtime.InteropServices.ExternalException){}};right.Children.Add(details);
   if(ok){var more=Link("Prepare this match","\uE707","prepare-more-"+index);more.Click+=()=>new MatchPreparationWindow(this,demo).ShowDialog();right.Children.Add(more);}
  }
  if(ok&&demo.CanPrepareAgain&&demo.Sha256 is { } again){var redo=Link("Prepare again","\uE72C","prepare-again-"+index);redo.Margin=new(0,10,0,0);redo.Click+=()=>AutomaticReplayImport.PrepareAgain(demo.Path,again);right.Children.Add(redo);}
  if(ok){var go=Label("New project",10,TextB,0.22);var arrowShift=new TranslateTransform();var arrow=Glyph("\uE72A",10,TextB);arrow.Margin=new(8,0,0,0);arrow.RenderTransform=arrowShift;
   var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,34,0,0),Opacity=0.7,Children={go,arrow}};right.Children.Add(row);
   var under=Underline(2,AccentB);var bar=new Rectangle{Width=2,Fill=AccentB,HorizontalAlignment=HorizontalAlignment.Left,Opacity=isSelected?1:0,Margin=new(-1,-1,0,-1)};
   card.Child=new Grid{Children={grid,under,bar}};
   card.Restyle=s=>{Motion.Tint(bg,s.Hot?Rgb(Raised):Rgb(Surface),180);Motion.Tint(border,s.IsKeyboardFocused?Rgb(Accent):s.Hot?Rgb(0x343B45):isSelected?Rgb(Accent,0x70):Rgb(Line),180);Slide(under,s.Hot);
    Motion.Run(row,OpacityProperty,s.Hot?1:0.7,180);Motion.Run(arrowShift,TranslateTransform.XProperty,s.Hot?4:0,280,Motion.Soft);};
   card.Click+=()=>{selectionAnchor=selected=demo;ShowNewProject(demo);};
  }
  else{grid.Opacity=badgeOverride is null?0.92:0.8;card.Child=grid;}
  return Reg(card,"demo-"+index);
 }
 // ---------- open / browse ----------
 async void OpenProject(string? path)
 {
  if(busy)return;
  if(path is null)
  {
   var folder=LoaderLaunch.Store.ProjectsFolder;var exists=await ExistsAsync(()=>Directory.Exists(folder));if(busy)return;
   var dialog=new Microsoft.Win32.OpenFileDialog{Title="Open project",Filter=OpenableFiles.ProjectFilter,InitialDirectory=exists is true?folder:""};
   if(dialog.ShowDialog(this)!=true)return;path=dialog.FileName;
  }
  if(OpenableFiles.Kind(path)==OpenableKind.Take)await OpenTakeAsync(path);else await OpenProjectAsync(path);
 }
 // A project, recording or replay dropped on the window.
 async void OpenFile(string path)
 {
  switch(OpenableFiles.Kind(path))
  {
   case OpenableKind.Project:await OpenProjectAsync(path);break;
   case OpenableKind.Take:await OpenTakeAsync(path);break;
   case OpenableKind.Replay:if(PageName!="home")GoHome();await AddDemoAsync(path);break;
  }
 }
 // A recorded take becomes a project (or reopens the one already made from it), then opens like any other project.
 internal async Task OpenTakeAsync(string path)
 {
  if(busy)return;var stop=false;string project;
  ShowReplayPreparation(TakeImport.ProjectName(path),"Reading the recording…",()=>stop=true);
  try{project=await Task.Run(()=>TakeImport.Import(LoaderLaunch.Store,path).ProjectPath);}
  catch(Exception error)when(error is not OutOfMemoryException){FinishReplayPreparationWait();if(!closed)ShowError("This recording can't be opened. "+error.Message,Details(error));return;}
  if(stop){EndReplayPreparation();return;}
  FinishReplayPreparationWait();if(!closed)await OpenProjectAsync(project);
 }
 // File-system checks the loader thread would otherwise make (a redirected, synced or offline Documents folder can block for
 // seconds) run on the thread pool with a time limit; null = no answer in time.
 internal const int ExistsTimeoutMs=1500;
 static async Task<bool?> ExistsAsync(Func<bool> probe){try{return await Task.Run(probe).WaitAsync(TimeSpan.FromMilliseconds(ExistsTimeoutMs));}catch(TimeoutException){return null;}}
 // The Error page shows one plain sentence; "Copy details" also carries the exception chain (raw parser text included).
 static string Details(Exception error){var lines=new List<string>();for(Exception? e=error;e is not null&&lines.Count<6;e=e.InnerException)lines.Add(e.GetType().Name+": "+e.Message);return string.Join(Environment.NewLine,lines);}
 // Validates the project and finds its demo off the UI thread; any failure shows the Error page (nothing is loaded).
 internal async Task OpenProjectAsync(string path)
 {
  if(busy)return;busy=true;var list=demos.ToArray();var inspector=inspect;
  using var cancel=new CancellationTokenSource();projectOpenCancel=cancel;
  try
  {
   (CineProject Project,DemoInfo Demo) resolved;
   try{resolved=await Task.Run(()=>ResolveProject(path,list,inspector),cancel.Token);}
   catch(InvalidDataException)
   {
    var project=await Task.Run(()=>CineProjectStore.Read(path),cancel.Token);
    if(project.Demo.SourceTake is not null)throw;
    ShowReplayPreparation(project.Name,"Checking the saved project's replay copy…",()=>cancel.Cancel());
    IProgress<ReplayPreparationItem?> progress=new Progress<ReplayPreparationItem?>(item=>{if(!closed&&ReferenceEquals(projectOpenCancel,cancel)&&!cancel.IsCancellationRequested)ShowReplayPreparation(project.Name,item?.Message??"Waiting for replay validation…",()=>cancel.Cancel());});
    var replay=await AutomaticReplayImport.ResolveSavedReplayAsync(project.Demo.Sha256,project.Demo.PathHint,progress.Report,cancel.Token);
    if(replay is null)throw;
    resolved=await Task.Run(()=>
    {
     var demo=(inspector??StudioLauncher.Inspect)(replay);
     if(!demo.Supported||!string.Equals(CineProjectStore.HashFile(replay),project.Demo.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException(demo.UnsupportedReason??"The saved project's exact replay could not be validated.");
     if(demo.DurationMs>0)CineProjectStore.Validate(project,demo.DurationMs);return(project,demo);
    },cancel.Token);
   }
   cancel.Token.ThrowIfCancellationRequested();projectOpenCancel=null;preparationCancel=null;busy=false;
   Choose(new LoaderChoice(resolved.Demo.Path,Path.GetFullPath(path),null,null),resolved.Project.Name,resolved.Demo.Title);
  }
  catch(OperationCanceledException){busy=false;EndReplayPreparation();}
  catch(Exception error)when(error is not OutOfMemoryException){busy=false;ShowError("This project can't be opened. "+error.Message,Details(error));}
  finally{if(ReferenceEquals(projectOpenCancel,cancel))projectOpenCancel=null;preparationCancel=null;busy=false;}
 }
 // The project's demo must be a supported demo whose SHA-256 matches; PathHint is only a place to look. Once the demo is known, its
 // recorded length (DemoInfo.DurationMs) bounds the campaths and playhead, as the caller's CineProjectStore.Open will.
 static (CineProject Project,DemoInfo Demo) ResolveProject(string path,DemoInfo[] list,Func<string,DemoInfo>? inspector)
 {
  var project=CineProjectStore.Read(path);
  if(project.Demo.SourceTake is { } capture)
  {
   var take=SourceTakeSession.Locate(project,path);
   return(project,new DemoInfo(take,capture.MapCode,"Valorant-Source recording",[],true,null){DurationMs=capture.DurationMs,Sha256=project.Demo.Sha256});
  }
  (CineProject,DemoInfo) Bound(DemoInfo demo){if(demo.DurationMs>0)CineProjectStore.Validate(project,demo.DurationMs);return(project,demo);}
  foreach(var demo in list.Where(d=>d.Supported&&File.Exists(d.Path)))if(CineProjectStore.HashFile(demo.Path)==project.Demo.Sha256)return Bound(demo);
  var hint=project.Demo.PathHint;
  if(hint.Length>0&&File.Exists(hint))
  {
   var info=list.FirstOrDefault(d=>Same(d.Path,hint))??inspector?.Invoke(hint);
   if(info is {Supported:false})throw new InvalidDataException($"Its demo ({Path.GetFileName(hint)}) is not supported yet. {info.UnsupportedReason}");
   if(info is {Supported:true}&&CineProjectStore.HashFile(hint)==project.Demo.Sha256)return Bound(info);
  }
  throw new InvalidDataException($"The demo it was made with is not available here (SHA-256 {project.Demo.Sha256[..12]}…). Use Browse demo to add that replay, then open the project again.");
 }
 async void BrowseDemo()
 {
  if(busy||inspect is null)return;
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Browse demo",Filter=OpenableFiles.ReplayFilter};if(dialog.ShowDialog(this)!=true)return;
  await AddDemoAsync(dialog.FileName);
 }
 // Inspects a browsed demo off the UI thread and lists it: supported ones become selectable, others show the reason.
 internal async Task AddDemoAsync(string path)
 {
  if(busy||inspect is null||demoList is null)return;
  var existing=demos.FindIndex(d=>Same(d.Path,path));
  if(existing>=0){if(named.TryGetValue("demo-"+existing,out var known)&&known is Pressable p){p.BringIntoView();p.ForceHot(true);await Task.Delay(700);p.ForceHot(false);}return;}
  var list=demoList;busy=true;var placeholder=Rise(DemoCard(new DemoInfo(path,Path.GetFileName(path),"Reading the replay header…",[],false,null),-1,"Inspecting"),0);list.Children.Insert(0,placeholder);
  var inspector=inspect;DemoInfo info;
  try{info=await Task.Run(()=>inspector(path));}
  catch(Exception error)when(error is not OutOfMemoryException){info=new DemoInfo(path,Path.GetFileName(path),"Could not read this file",[],false,error.Message);}
  finally{busy=false;}
  manualDemos.RemoveAll(d=>Same(d.Path,info.Path));manualDemos.Insert(0,info);if(info.Supported)selectionAnchor=selected=info;RefreshDemoList();
  if(demoList==list)FillDemos(info);
 }
 void FillDemos(DemoInfo? fresh,bool animate=true)
 {
  if(demoList is null)return;demoList.Children.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("demo-",StringComparison.Ordinal)).ToList())named.Remove(key);
  for(var i=0;i<demos.Count;i++){var card=DemoCard(demos[i],i);demoList.Children.Add(!animate?card:fresh is null?Rise(card,300+i*60):demos[i]==fresh?Rise(card,0):card);}
  if(demos.Count==0)demoList.Children.Add(Empty("\uE714","No demos yet","Download a match replay in VALORANT and it appears here by itself. Browse demo opens a .vrf file from another folder."));
  if(demoFolderStatus is not null)demoFolderStatus.Text=discoveryStatus;
  if(demoCount is not null)demoCount.Text=DemoCount();if(createButton is not null)createButton.IsEnabled=demos.Any(d=>d.Supported);
 }
 // ---------- new project ----------
 void ShowNewProject(DemoInfo? demo)
 {
  if(busy)return;selected=demo??selected??demos.FirstOrDefault(d=>d.Supported);if(selected is null)return;selectionAnchor=selected;
  Navigate(BuildNewProject(),"new",1);Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{nameBox?.Focus();nameBox?.SelectAll();});
 }
 FrameworkElement BuildNewProject()
 {
  named.Clear();var store=LoaderLaunch.Store;var root=new Grid{Margin=new(64,26,64,36)};
  root.ColumnDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new(56)});root.ColumnDefinitions.Add(new(){Width=new(380)});
  var left=new StackPanel{MaxWidth=580,HorizontalAlignment=HorizontalAlignment.Left};
  var back=Link("Back","\uE72B","back");back.Click+=GoHome;left.Children.Add(Rise(back,0,0));
  var over=Label("New project",11,AccentB,0.3);over.Margin=new(0,28,0,0);left.Children.Add(Rise(over,60,10));
  var head=Heading("Name your film",58);head.Margin=new(0,16,0,0);left.Children.Add(Rise(head,100,16));
  var about=Txt("A project keeps your campaths, render settings and notes in one file. The replay itself is never changed.",14,MutedB,null,500,true);about.Margin=new(0,18,0,0);left.Children.Add(Rise(about,150,10));
  var nameField=Reg(new TextBox{Style=textBox,Text=suggestedName},"name");var folderField=Reg(new TextBox{Style=textBox,Text=store.ProjectsFolder},"folder");nameBox=nameField;folderBox=folderField;
  left.Children.Add(Rise(Field("Project name",nameField,30),200,10));
  var folderRow=new Grid();folderRow.ColumnDefinitions.Add(new());folderRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});folderRow.Children.Add(folderField);
  var pick=Secondary("Browse","\uE8B7","browse-folder",null,46);pick.Margin=new(10,0,0,0);pick.Width=140;Grid.SetColumn(pick,1);folderRow.Children.Add(pick);
  pick.Click+=()=>PickFolder(folderField);
  left.Children.Add(Rise(Field("Save in",folderRow,20),240,10));
  var hintRow=new DockPanel{Margin=new(1,12,0,0)};hintIcon=Glyph("\uE8E5",11,DimB);hintIcon.Margin=new(0,0,9,0);hintRow.Children.Add(hintIcon);hint=Txt("",12,DimB);hintRow.Children.Add(hint);
  left.Children.Add(Rise(hintRow,260,6));
  var rows=new StackPanel();demoPickRows=rows;FillDemoRows();
  left.Children.Add(Rise(Field("Demo",rows,24),290,10));
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,30,0,0)};
  var create=Primary("Create project","create","Enter");newProjectCreate=create;create.Width=264;create.Click+=Create;buttons.Children.Add(create);
  var cancel=Link("Cancel",null,"cancel");cancel.Margin=new(28,0,0,0);cancel.VerticalAlignment=VerticalAlignment.Center;cancel.Click+=GoHome;buttons.Children.Add(cancel);
  left.Children.Add(Rise(buttons,340,10));
  var scroll=new ScrollViewer{Content=left,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};root.Children.Add(scroll);
  summary=new StackPanel();var panel=new Border{Background=PanelB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(2),Padding=new(30,28,30,28),VerticalAlignment=VerticalAlignment.Top,Margin=new(0,62,0,0),Child=summary};
  var side=Rise(panel,220,0);Grid.SetColumn(side,2);root.Children.Add(side);FillSummary();
  nameField.TextChanged+=(_,_)=>UpdateHint(false);folderField.TextChanged+=(_,_)=>UpdateHint(false);UpdateHint(false);
  return root;
 }
 async void PickFolder(TextBox field)
 {
  if(busy)return;var start=field.Text.Trim();var exists=CineProjectStore.FolderProblem(start) is null?await ExistsAsync(()=>Directory.Exists(start)):false;if(busy||PageName!="new")return;
  var d=new Microsoft.Win32.OpenFolderDialog{Title="Save the project in",InitialDirectory=exists is true?start:""};if(d.ShowDialog(this)==true)field.Text=d.FolderName;
 }
 FrameworkElement Field(string label,FrameworkElement input,double top)
 {
  var stack=new StackPanel{Margin=new(0,top,0,0)};var l=Label(label,9,MutedB,0.24);l.HorizontalAlignment=HorizontalAlignment.Left;l.Margin=new(1,0,0,11);stack.Children.Add(l);stack.Children.Add(input);return stack;
 }
 readonly List<(DemoInfo Demo,Action<bool> Set)> demoRows=[];
 void FillDemoRows()
 {
  if(demoPickRows is not { } rows)return;rows.Children.Clear();demoRows.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("demo-row-",StringComparison.Ordinal)).ToArray())named.Remove(key);
  foreach(var demo in demos.Where(d=>d.Supported))rows.Children.Add(DemoRow(demo,rows));
  if(demos.Any(d=>!d.Supported)){var note=Txt("Other demos are listed on Home with their preparation status.",12,DimB);note.Margin=new(1,4,0,0);rows.Children.Add(note);}
 }
 FrameworkElement DemoRow(DemoInfo demo,StackPanel rows)
 {
  if(rows.Children.Count==0)demoRows.Clear();
  var bg=Live(Well);var border=Live(Line);var ring=Live(LineHi);var dot=new Ellipse{Width=6,Height=6,Fill=AccentB,RenderTransformOrigin=new(0.5,0.5),RenderTransform=new ScaleTransform(0,0)};
  var grid=new Grid{Margin=new(16,12,16,12)};grid.ColumnDefinitions.Add(new(){Width=new(30)});grid.ColumnDefinitions.Add(new());
  grid.Children.Add(new Grid{Width=16,Height=16,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Children={new Ellipse{Stroke=ring,StrokeThickness=1.4},dot}});
  var texts=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(texts,1);texts.Children.Add(Txt(demo.Title,14,TextB,FontWeights.SemiBold));var s=Txt(demo.Subtitle,12,MutedB);s.Margin=new(0,2,0,0);texts.Children.Add(s);grid.Children.Add(texts);
  var row=new Pressable{Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(2),Margin=new(0,0,0,8),Child=grid};
  void Set(bool on){Motion.Tint(ring,on?Rgb(Accent):Rgb(LineHi),160);Motion.Tint(border,on?Rgb(Accent,0x80):row.Hot?Rgb(0x343B45):Rgb(Line),160);Motion.Tint(bg,on?Rgb(0x10151C):Rgb(Well),160);
   Motion.Run((ScaleTransform)dot.RenderTransform,ScaleTransform.ScaleXProperty,on?1:0,260,Motion.Pop);Motion.Run((ScaleTransform)dot.RenderTransform,ScaleTransform.ScaleYProperty,on?1:0,260,Motion.Pop);}
  row.Restyle=p=>Set(selected==demo);row.Click+=()=>{selectionAnchor=selected=demo;foreach(var (d,set) in demoRows)set(d==demo);if(newProjectCreate is not null)newProjectCreate.IsEnabled=demo.Supported;FillSummary();};
  demoRows.Add((demo,Set));Set(selected==demo);return Reg(row,"demo-row-"+(demoRows.Count-1));
 }
 void FillSummary()
 {
  if(summary is null)return;summary.Children.Clear();if(selected is null){summary.Children.Add(Txt("The selected replay is no longer available. Choose another ready demo.",14,MutedB,null,double.PositiveInfinity,true));return;}
  var l=Label("Demo",9,DimB,0.26);l.HorizontalAlignment=HorizontalAlignment.Left;summary.Children.Add(l);
  var t=Txt(selected.Title,19,TextB,FontWeights.SemiBold);t.Margin=new(0,14,0,0);summary.Children.Add(t);
  var s=Txt(selected.Subtitle,13,MutedB,null,double.PositiveInfinity,true);s.Margin=new(0,4,0,0);summary.Children.Add(s);
  var table=new StackPanel{Margin=new(0,22,0,0)};
  foreach(var (label,value) in selected.Facts)
  {
   var row=new Grid{Height=40};row.Children.Add(new Rectangle{Height=1,Fill=LineB,VerticalAlignment=VerticalAlignment.Bottom});
   var k=Label(label,8.5,DimB,0.22);k.VerticalAlignment=VerticalAlignment.Center;k.HorizontalAlignment=HorizontalAlignment.Left;row.Children.Add(k);
   var v=Txt(value,13,TextB);v.VerticalAlignment=VerticalAlignment.Center;v.HorizontalAlignment=HorizontalAlignment.Right;row.Children.Add(v);table.Children.Add(row);
  }
  summary.Children.Add(table);
  var note=Txt("Replays with a data pack (match data, and a map pack for their map) can be loaded; other demos are listed as not supported yet, never loaded.",12,DimB,null,double.PositiveInfinity,true);note.Margin=new(0,22,0,0);summary.Children.Add(note);
  summary.Opacity=0;Motion.Run(summary,OpacityProperty,1,260);
 }
 const string Taken="A project with this name already exists in this folder. Open it or pick another name.",Slow="The folder did not answer in time. Check the drive, or choose another folder.";
 static string? RuleProblem(string name,string folder)=>CineProjectStore.NameProblem(name)??CineProjectStore.FolderProblem(folder);
 // Name and folder rules are checked as you type (strings only). Whether the file already exists is asked on the thread pool,
 // 150 ms after the last keystroke, and a stale answer (the text changed meanwhile) is dropped.
 void UpdateHint(bool shake)
 {
  if(nameBox is null||folderBox is null)return;
  var name=nameBox.Text.Trim();var folder=folderBox.Text.Trim();var version=++hintVersion;
  if(RuleProblem(name,folder) is { } problem){ShowHint(problem,shake);return;}
  var target=CineProjectStore.ProjectPath(Path.GetFullPath(folder),name);ShowHint(null,false,target);_=CheckTakenAsync(version,target);
 }
 async Task CheckTakenAsync(int version,string target)
 {
  await Task.Delay(150);if(version!=hintVersion)return;
  var exists=await ExistsAsync(()=>File.Exists(target)||Directory.Exists(target));if(version==hintVersion&&exists is true)ShowHint(Taken,false);
 }
 void ShowHint(string? problem,bool shake,string? target=null)
 {
  if(hint is null||hintIcon is null)return;
  if(problem is null){hint.Text="Saves as "+target;hint.Foreground=DimB;hintIcon.Text="\uE8E5";hintIcon.Foreground=DimB;return;}
  hint.Text=problem;hint.Foreground=Solid(Danger,0xE0);hintIcon.Text="\uE7BA";hintIcon.Foreground=DangerB;
  if(shake&&hint.Parent is FrameworkElement row)
  {
   var shift=new TranslateTransform();row.RenderTransform=shift;var a=new DoubleAnimationUsingKeyFrames{Duration=TimeSpan.FromMilliseconds(380)};
   foreach(var (t,x) in new[]{(0,0d),(60,-7d),(130,6d),(200,-4d),(270,2d),(380,0d)})a.KeyFrames.Add(new EasingDoubleKeyFrame(x,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t))));
   shift.BeginAnimation(TranslateTransform.XProperty,a);
  }
 }
 // The existence check runs off the UI thread; the store's Create refuses an existing file again on the caller's side.
 async void Create()
 {
  if(nameBox is null||folderBox is null||busy)return;
  var name=nameBox.Text.Trim();var folder=folderBox.Text.Trim();
  if(RuleProblem(name,folder) is not null||selected is not {Supported:true} demo){UpdateHint(true);return;}
  var target=CineProjectStore.ProjectPath(Path.GetFullPath(folder),name);bool? exists;
  busy=true;try{exists=await ExistsAsync(()=>File.Exists(target)||Directory.Exists(target));}finally{busy=false;}
  if(PageName!="new"||nameBox.Text.Trim()!=name||folderBox.Text.Trim()!=folder)return;
  if(exists is not false){hintVersion++;ShowHint(exists is null?Slow:Taken,true);return;}
  Choose(new LoaderChoice(demo.Path,null,name,Path.GetFullPath(folder)),name,demo.Title);
 }
 // ---------- loading ----------
 // Re-entering Loading with the same steps (the caller's BeginLoading right after a choice) updates the page in place.
 internal void ShowLoading(string title,string? subtitle,IReadOnlyList<LoaderStep> steps,double start,Action? cancel=null)
 {
  preparationCancel=cancel;
  var same=PageName=="loading"&&progress is not null&&progress.Steps.Select(s=>s.Label).SequenceEqual(steps.Select(s=>s.Label));
  progress=new LoaderProgress(steps,start);shownFraction=0;shownStep=-1;
  if(same&&loadTitle is not null&&loadSub is not null&&loadFill is not null){loadTitle.Text=title;if(subtitle is not null)loadSub.Text=subtitle;loadFill.BeginAnimation(WidthProperty,null);loadFill.Width=0;if(loadLast is not null)loadLast.Text="";}
  else Navigate(BuildLoading(title,subtitle??"",steps),"loading",PageName==""?0:1);
  ticker?.Stop();ticker=new DispatcherTimer(DispatcherPriority.Render,Dispatcher){Interval=TimeSpan.FromMilliseconds(100)};ticker.Tick+=(_,_)=>Refresh();ticker.Start();Refresh();
 }
 internal void ShowReplayPreparation(string title,string message,Action cancel)
 {
  busy=true;
  if(PageName=="loading"&&preparationCancel is not null&&loadTitle is not null&&loadSub is not null){preparationCancel=cancel;loadTitle.Text=title;loadSub.Text=message;return;}
  ShowLoading(title,message,[new("Validating saved replay",1,"saved replay validated")],InitProfile.Seconds,cancel);
 }
 internal void FinishReplayPreparationWait(){preparationCancel=null;busy=false;}
 internal void EndReplayPreparation(){FinishReplayPreparationWait();if(!closed)GoHome();}
 FrameworkElement BuildLoading(string title,string subtitle,IReadOnlyList<LoaderStep> steps)
 {
  named.Clear();stepRows.Clear();var root=new Grid();
  var column=new StackPanel{Width=760,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,0,24)};
  var over=Label("Loading",11,AccentB,0.32);over.HorizontalAlignment=HorizontalAlignment.Left;column.Children.Add(Rise(over,0,8));
  loadTitle=Heading(title,58);loadTitle.Margin=new(0,18,0,0);loadTitle.HorizontalAlignment=HorizontalAlignment.Left;column.Children.Add(Rise(loadTitle,50,14));
  loadSub=Txt(subtitle,14,MutedB);loadSub.Margin=new(0,14,0,0);column.Children.Add(Rise(loadSub,90,8));
  var numbers=new DockPanel{Margin=new(0,46,0,0),LastChildFill=false};
  loadPercent=new Tracked("0",46,0.02,FontWeights.Bold,FontStretches.Condensed,TextB){VerticalAlignment=VerticalAlignment.Bottom};numbers.Children.Add(loadPercent);
  var pct=new Tracked("%",20,0,FontWeights.Bold,FontStretches.Condensed,MutedB){VerticalAlignment=VerticalAlignment.Bottom,Margin=new(6,0,0,0)};numbers.Children.Add(pct);
  loadStep=Label("",9.5,MutedB,0.26);loadStep.VerticalAlignment=VerticalAlignment.Bottom;DockPanel.SetDock(loadStep,Dock.Right);numbers.Children.Insert(0,loadStep);
  column.Children.Add(Rise(numbers,130,8));
  loadTrack=new Border{Height=3,Background=Solid(0x1A1F26),CornerRadius=new(1.5),Margin=new(0,18,0,0)};
  var shimmer=new Rectangle{Width=160,HorizontalAlignment=HorizontalAlignment.Left,RenderTransform=new TranslateTransform(-160,0),Fill=Frozen(new LinearGradientBrush(new GradientStopCollection{new GradientStop(Rgb(White,0),0),new GradientStop(Rgb(White,0x70),0.5),new GradientStop(Rgb(White,0),1)},0))};
  loadFill=new Border{Width=0,HorizontalAlignment=HorizontalAlignment.Left,Background=AccentB,CornerRadius=new(1.5),ClipToBounds=true,Child=shimmer,Effect=new DropShadowEffect{Color=Rgb(Accent),BlurRadius=14,ShadowDepth=0,Opacity=0.6}};
  loadTrack.Child=loadFill;loadTrack.SizeChanged+=(_,_)=>{if(loadFill is not null&&loadTrack is not null){loadFill.BeginAnimation(WidthProperty,null);loadFill.Width=shownFraction*loadTrack.ActualWidth;}};
  ((TranslateTransform)shimmer.RenderTransform).BeginAnimation(TranslateTransform.XProperty,Capped(new DoubleAnimation(-160,800,new Duration(TimeSpan.FromMilliseconds(1900))){RepeatBehavior=RepeatBehavior.Forever,EasingFunction=Motion.Out}));
  column.Children.Add(Rise(loadTrack,150,0));
  var list=new StackPanel{Margin=new(0,40,0,0)};
  for(var i=0;i<steps.Count;i++)list.Children.Add(Rise(StepRow(i,steps[i].Label),200+i*55,10));
  column.Children.Add(list);
  var foot=new DockPanel{Margin=new(0,30,0,0),LastChildFill=false};
  var el=Label("Elapsed",9,DimB,0.26);el.VerticalAlignment=VerticalAlignment.Center;foot.Children.Add(el);
  loadElapsed=new Tracked("0:00",13,0.06,FontWeights.SemiBold,FontStretches.SemiCondensed,TextB){Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};foot.Children.Add(loadElapsed);
  loadLast=Txt("",11.5,DimB);loadLast.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(loadLast,Dock.Right);foot.Children.Insert(0,loadLast);
  column.Children.Add(Rise(foot,200+steps.Count*55,6));
  if(preparationCancel is not null){var back=Link("Cancel opening",null,"cancel-replay-opening");back.Margin=new(0,24,0,0);back.HorizontalAlignment=HorizontalAlignment.Left;back.Click+=()=>preparationCancel?.Invoke();column.Children.Add(back);}
  root.Children.Add(Slashes(HorizontalAlignment.Right,0.6));root.Children.Add(column);return root;
 }
 FrameworkElement StepRow(int index,string label)
 {
  var grid=new Grid{Height=44};grid.ColumnDefinitions.Add(new(){Width=new(34)});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  grid.Children.Add(new Rectangle{Height=1,Fill=LineB,VerticalAlignment=VerticalAlignment.Bottom,Opacity=0.8});Grid.SetColumnSpan(grid.Children[0],3);
  var ring=Live(LineHi);var discScale=new ScaleTransform(0,0);var pulse=new Ellipse{Width=6,Height=6,Fill=AccentB,Opacity=0};
  var disc=new Grid{Width=16,Height=16,RenderTransformOrigin=new(0.5,0.5),RenderTransform=discScale,Children={new Ellipse{Fill=AccentB}}};
  var check=Glyph("\uE73E",8.5,InkB);check.HorizontalAlignment=HorizontalAlignment.Center;check.FontWeight=FontWeights.Bold;disc.Children.Add(check);
  var marker=new Grid{Width=16,Height=16,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Children={new Ellipse{Stroke=ring,StrokeThickness=1.3},pulse,disc}};grid.Children.Add(marker);
  var color=Live(Dim);var text=Txt(label,14,color);text.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(text,1);grid.Children.Add(text);
  var time=Txt("",12,DimB);time.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(time,2);grid.Children.Add(time);
  var state=-1;
  stepRows.Add(()=>
  {
   if(progress is null)return;var now=index<progress.Current?2:index==progress.Current?1:0;
   if(now==2){var d=progress.Durations[index];time.Text=double.IsNaN(d)?"":d<0.05?"<0.1 s":$"{d.ToString("0.0",CultureInfo.InvariantCulture)} s";}
   if(now==state)return;state=now;
   Motion.Tint(color,now==1?Rgb(Text):now==2?Rgb(Muted):Rgb(Dim),220);Motion.Tint(ring,now==1?Rgb(Accent):now==2?Rgb(Accent,0):Rgb(LineHi),220);text.FontWeight=now==1?FontWeights.SemiBold:FontWeights.Normal;
   if(now==1){pulse.BeginAnimation(OpacityProperty,Capped(new DoubleAnimation(0.25,1,new Duration(TimeSpan.FromMilliseconds(720))){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=Motion.Out}));}
   else{pulse.BeginAnimation(OpacityProperty,null);pulse.Opacity=0;}
   Motion.Run(discScale,ScaleTransform.ScaleXProperty,now==2?1:0,380,Motion.Pop);Motion.Run(discScale,ScaleTransform.ScaleYProperty,now==2?1:0,380,Motion.Pop);
   if(now!=2)time.Text=now==1?"…":"";
  });
  return grid;
 }
 static T Capped<T>(T timeline) where T:Timeline{Timeline.SetDesiredFrameRate(timeline,60);return timeline;}
 static string Clock(double seconds){var s=Math.Max(0,(int)seconds);return $"{s/60}:{s%60:00}";}
 void Refresh()
 {
  if(progress is null||loadPercent is null||loadFill is null||loadTrack is null||loadStep is null||loadElapsed is null)return;
  var now=InitProfile.Seconds;var f=progress.Fraction(now);
  if(Math.Abs(f-shownFraction)>0.0005){shownFraction=f;Motion.Run(loadFill,WidthProperty,f*loadTrack.ActualWidth,480,Motion.Out,0,null,null,60);loadPercent.Text=((int)Math.Floor(f*100+1e-9)).ToString(CultureInfo.InvariantCulture);}
  loadElapsed.Text=Clock(now-progress.Started);
  if(progress.Current!=shownStep){shownStep=progress.Current;foreach(var row in stepRows)row();loadStep.Text=progress.Done?"Done":$"Step {progress.Current+1} of {progress.Steps.Count}";}
  else foreach(var row in stepRows)row();
 }
 internal void OnMark(string step,double seconds)
 {
  if(progress is null||PageName!="loading")return;progress.Mark(step,seconds);
  if(loadLast is not null)loadLast.Text=Footer(step,seconds-progress.Started);Refresh();
 }
 // "Map read  ·  4.2 s": a plain label and the time since loading began (the same clock as Elapsed), never a raw mark name.
 internal static string Footer(string mark,double sinceStart)=>$"{LoaderLaunch.Friendly(mark)}  ·  {Math.Max(0,sinceStart).ToString("0.0",CultureInfo.InvariantCulture)} s";
 internal string? FooterText=>loadLast?.Text;
 internal async Task FinishAsync()
 {
  ClosingByFinish=true;WasActive=IsActive;ticker?.Stop();
  if(progress is not null&&PageName=="loading"&&loadFill is not null&&loadTrack is not null&&loadPercent is not null)
  {
   progress.Complete(InitProfile.Seconds);shownStep=-1;Refresh();shownFraction=1;Motion.Run(loadFill,WidthProperty,loadTrack.ActualWidth,300,Motion.Out);loadPercent.Text="100";
   await Task.Delay(420);
  }
  Motion.Run(frame,OpacityProperty,0,300,Motion.In);Motion.Run(frameShift,TranslateTransform.YProperty,-18,320,Motion.In);
  await Task.Delay(340);Close();
 }
 // ---------- error ----------
 internal void ShowError(string message,string? details=null)
 {
  ticker?.Stop();busy=false;preparationCancel=null;named.Clear();ErrorText=message;ErrorDetails=details is null?message:message+Environment.NewLine+Environment.NewLine+details;var copied=ErrorDetails;
  var root=new Grid();var column=new StackPanel{Width=680,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,0,40)};
  var icon=new Grid{Width=46,Height=46,HorizontalAlignment=HorizontalAlignment.Left,Children={new Ellipse{Stroke=DangerB,StrokeThickness=1.5}}};
  var mark=new Tracked("!",20,0,FontWeights.Bold,FontStretches.Normal,DangerB){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};icon.Children.Add(mark);
  column.Children.Add(Rise(icon,0,8));
  var over=Label("Something went wrong",11,MutedB,0.32);over.HorizontalAlignment=HorizontalAlignment.Left;over.Margin=new(0,28,0,0);column.Children.Add(Rise(over,50,8));
  var head=Heading("Could not open",58);head.HorizontalAlignment=HorizontalAlignment.Left;head.Margin=new(0,16,0,0);column.Children.Add(Rise(head,90,14));
  var callout=new Grid{Margin=new(0,28,0,0)};callout.Children.Add(new Border{Background=PanelB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(2)});
  callout.Children.Add(new Rectangle{Width=2,Fill=DangerB,HorizontalAlignment=HorizontalAlignment.Left});
  var body=Txt(message,14,TextB,null,double.PositiveInfinity,true);body.Margin=new(24,18,24,18);callout.Children.Add(body);column.Children.Add(Rise(callout,140,10));
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,30,0,0)};
  var back=Secondary("Back","\uE72B","back","Esc");back.Width=220;back.Click+=GoHome;buttons.Children.Add(back);
  var copy=Link("Copy details","\uE8C8","copy");copy.Margin=new(28,0,0,0);copy.VerticalAlignment=VerticalAlignment.Center;
  copy.Click+=()=>{try{Clipboard.SetText(copied);}catch(ExternalException){}};buttons.Children.Add(copy);
  column.Children.Add(Rise(buttons,190,8));root.Children.Add(Slashes(HorizontalAlignment.Right,0.6));root.Children.Add(column);
  Navigate(root,"error",PageName==""?0:1);
 }
 // ---------- checks only ----------
 internal void Press(string name){if(named.TryGetValue(name,out var e)&&e is Pressable p)p.Invoke();else throw new InvalidOperationException($"No control \"{name}\" on page \"{PageName}\".");}
 internal void Hover(string name,bool hot){if(named.TryGetValue(name,out var e)&&e is Pressable p)p.ForceHot(hot);else throw new InvalidOperationException($"No control \"{name}\" on page \"{PageName}\".");}
 internal void SetField(string name,string text){if(named.TryGetValue(name,out var e)&&e is TextBox box)box.Text=text;else throw new InvalidOperationException($"No field \"{name}\" on page \"{PageName}\".");}
 internal string? HintText=>hint?.Text;
 internal void PressKey(Key key)
 {
  var source=PresentationSource.FromVisual(this)??throw new InvalidOperationException("No presentation source.");
  RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
 }
 internal string? ErrorText {get;private set;}
 internal string? ErrorDetails {get;private set;}
 internal IReadOnlyList<DemoInfo> Demos=>demos;
 internal bool Has(string name)=>named.ContainsKey(name);
 internal void ForceProgress(double fraction,double elapsed,string lastMark,double lastMarkSinceStart)
 {
  if(progress is null||loadFill is null||loadTrack is null||loadPercent is null||loadElapsed is null||loadLast is null||loadStep is null)throw new InvalidOperationException("Not loading.");
  ticker?.Stop();progress.Force(fraction);shownFraction=fraction;loadFill.BeginAnimation(WidthProperty,null);loadFill.Width=fraction*loadTrack.ActualWidth;
  loadPercent.Text=((int)Math.Round(fraction*100)).ToString(CultureInfo.InvariantCulture);loadElapsed.Text=Clock(elapsed);loadLast.Text=Footer(lastMark,lastMarkSinceStart);loadStep.Text=$"Step {progress.Current+1} of {progress.Steps.Count}";
  foreach(var row in stepRows)row();
 }
 internal void CountRenderTicks(bool on)
 {
  if(on==counting)return;counting=on;
  if(on)CompositionTarget.Rendering+=OnFrame;else CompositionTarget.Rendering-=OnFrame;
 }
 void OnFrame(object? sender,EventArgs e)=>frames++;
 // Completes after the next render tick on this thread (animations have advanced) once the higher-priority work has drained, so
 // a capture taken after it shows the animation state at that moment rather than a frame starved by back-to-back captures.
 internal async Task AfterRenderTickAsync()
 {
  var tick=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);EventHandler? handler=null;
  handler=(_,_)=>{CompositionTarget.Rendering-=handler;tick.TrySetResult();};CompositionTarget.Rendering+=handler;
  await tick.Task;await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
 }
 // Headless capture of the window content (off-screen, no screen pixels read), clipped to the Windows 11 corner radius.
 internal void CaptureMapPreparation(string path)=>new MapPreparationWindow(this).CaptureTo(path);
 // Invented facts: a map under way, agents that are ready, skins still to make and no tools for the rest.
 internal void CaptureMatchPreparation(string path)
 {
  var facts=new MatchFacts("",MapPreparationPlan.Maps[0],false,true,[new("a1","Gun_One_PrimaryAsset","L","C"),new("b2","Gun_Two_PrimaryAsset","L","C")],false,false,new HashSet<string>(["mapkit","characters","cosmetics"]));var steps=MapPreparationMatch.Steps(facts);
  var window=new MatchPreparationWindow(this,"A match on Abyss",(_,_)=>facts);window.Show([..steps.Select(s=>s.Key=="map"?s with{State=MatchStepState.Working,Progress=0.4,Text="Step 3 of 7: Exporting part 20 of 69."}:s)]);MapPreparationWindow.Capture(window,path);
 }
 internal void Capture(string path)
 {
  frame.UpdateLayout();var dpi=VisualTreeHelper.GetDpi(frame);double w=frame.ActualWidth,h=frame.ActualHeight;
  var bitmap=new RenderTargetBitmap((int)Math.Ceiling(w*dpi.DpiScaleX),(int)Math.Ceiling(h*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);
  var visual=new DrawingVisual();var bounds=new Rect(0,0,w,h);
  using(var dc=visual.RenderOpen())
  {
   dc.PushClip(new RectangleGeometry(bounds,8,8));
   dc.DrawRectangle(new VisualBrush(frame){Stretch=Stretch.None,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds,ViewportUnits=BrushMappingMode.Absolute,Viewport=bounds,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,bounds);
   dc.Pop();dc.DrawRoundedRectangle(null,new Pen(Solid(0x1E232A),1),new Rect(0.5,0.5,w-1,h-1),8,8);
  }
  bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);encoder.Save(file);
 }
}
