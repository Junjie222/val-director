using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using static ValorantMvm.LoaderTheme;
using Rectangle=System.Windows.Shapes.Rectangle;
using ShapePath=System.Windows.Shapes.Path;
namespace ValorantMvm;

// The start screen's palette and type: the editor's own colours (App.xaml) and plain Segoe UI. Frozen brushes and FontFamily
// objects only, so they are safe on the loader's own thread. Nothing here reads Application.Current.
static class LoaderTheme
{
 public const uint Ink=0x1C1C1C,Surface=0x222222,Raised=0x2E2E2E,RaisedHi=0x3A3A3A,Header=0x262626,Well=0x0F0F0F,Line=0x303030,LineHi=0x3C3C3C,Text=0xD4D4D4,Muted=0x9A9A9A,Dim=0x858585,Accent=0x0E70E0,AccentText=0x58A6FF,Queue=0x8FA8C8,Ready=0x4CC25A,Amber=0xE0A84F,Danger=0xE5534B,White=0xFFFFFF;
 public static Color Rgb(uint v,byte a=255)=>Color.FromArgb(a,(byte)(v>>16),(byte)(v>>8),(byte)v);
 public static SolidColorBrush Solid(uint v,byte a=255){var b=new SolidColorBrush(Rgb(v,a));b.Freeze();return b;}
 public static SolidColorBrush Live(uint v,byte a=255)=>new(Rgb(v,a));
 public static readonly SolidColorBrush InkB=Solid(Ink),PanelB=Solid(Surface),RaisedB=Solid(Raised),HeaderB=Solid(Header),DividerB=Solid(0x0A0A0A),LineB=Solid(Line),LineHiB=Solid(LineHi),TextB=Solid(Text),MutedB=Solid(Muted),DimB=Solid(Dim),AccentB=Solid(Accent),AccentTextB=Solid(AccentText),QueueB=Solid(Queue),
  ReadyB=Solid(Ready),AmberB=Solid(Amber),DangerB=Solid(Danger),ClearB=Solid(0,0),ContentB=Solid(0x151515);
 public static readonly FontFamily Body=new("Segoe UI"),Glyphs=new("Segoe MDL2 Assets");
}

// What moves: the progress bar, the fade that uncovers the editor, and the short change from one tab or page to the next.
static class Motion
{
 static readonly IEasingFunction Out=Frozen(new CubicEase{EasingMode=EasingMode.EaseOut});
 static IEasingFunction Frozen(EasingFunctionBase e){e.Freeze();return e;}
 // Off when Windows' own animations are off, and in automation unless a check asks for them.
 internal static bool ForChecks;
 internal static bool On=>ForChecks||!NativePlacement.Offscreen&&SystemParameters.ClientAreaAnimation;
 internal const double PageMs=190;
 // A view arrives: it fades in and settles over a few pixels, then is left without a trace so text is sharp again.
 public static void Enter(FrameworkElement view,double from,Action? done=null)
 {
  if(!On){Settle(view);done?.Invoke();return;}
  var shift=new TranslateTransform(from,0);view.RenderTransform=shift;view.Opacity=1;
  var fade=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(PageMs)){EasingFunction=Out};var slide=new DoubleAnimation(from,0,TimeSpan.FromMilliseconds(PageMs)){EasingFunction=Out};
  fade.Completed+=(_,_)=>{if(ReferenceEquals(view.RenderTransform,shift))Settle(view);done?.Invoke();};shift.BeginAnimation(TranslateTransform.XProperty,slide);view.BeginAnimation(UIElement.OpacityProperty,fade);
 }
 static void Settle(FrameworkElement view){view.BeginAnimation(UIElement.OpacityProperty,null);view.RenderTransform=Transform.Identity;}
 // fps caps the loading bar so the loader leaves CPU to the load it is showing.
 public static void Run(IAnimatable target,DependencyProperty property,double to,double ms,int? fps=null)
 {
  var a=new DoubleAnimation(to,new Duration(TimeSpan.FromMilliseconds(Math.Max(1,ms)))){EasingFunction=Out};if(fps is { } rate)Timeline.SetDesiredFrameRate(a,rate);
  target.BeginAnimation(property,a,HandoffBehavior.SnapshotAndReplace);
 }
}

// A focusable, keyboard-pressable surface; visuals come from Restyle (hover/press/focus).
sealed class Pressable : Border
{
 bool down,forced,twice;
 public event Action? Click;
 public event Action? DoubleClick;
 public Action<Pressable>? Restyle;
 public bool Hot=>(IsMouseOver||forced)&&IsEnabled;
 public bool Down=>down;
 public Pressable()
 {
  Focusable=true;FocusVisualStyle=null;Cursor=Cursors.Hand;Background=ClearB;SnapsToDevicePixels=true;
  MouseEnter+=(_,_)=>Update();MouseLeave+=(_,_)=>Update();
  MouseLeftButtonDown+=(_,e)=>{if(!IsEnabled||Click is null)return;down=true;twice=e.ClickCount==2&&DoubleClick is not null;CaptureMouse();Update();e.Handled=true;};
  MouseLeftButtonUp+=(_,e)=>{if(!down)return;down=false;var p=e.GetPosition(this);ReleaseMouseCapture();Update();e.Handled=true;if(p.X>=0&&p.Y>=0&&p.X<=ActualWidth&&p.Y<=ActualHeight){if(twice)DoubleClick?.Invoke();else Invoke();}};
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

// The start screen: Projects and Demos (LoaderHome), Play yourself (LoaderPlay), Setup (LoaderSetup), New project, Loading (real step progress) and Error. Runs on its own STA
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
 readonly Grid host=new(){ClipToBounds=true};
 readonly Style plainText;
 readonly Style textBox;
 readonly Dictionary<string,FrameworkElement> named=new(StringComparer.Ordinal);
 readonly List<DemoInfo> manualDemos=[];
 List<DemoInfo> bundledDemos=[];
 DemoInfo? requestedDemo;
 IReadOnlyList<DemoInfo> registryDemos=[];
 bool liveRegistry;MatchReadiness? readiness;
 long requestedRegistryRevision=long.MinValue;
 IReadOnlyList<DemoInfo> actualDemos=[];
 DemoDiscovery? discovery;
 DemoInfo? selectionAnchor;
 volatile bool closed;
 string discoveryStatus="Checking VALORANT's Demos folder…";
 StackPanel? demoPickRows;
 Pressable? newProjectCreate;
 bool newProjectDemoLocked;
 readonly TextBlock maxGlyph;
 List<DemoInfo> demos=[];
 int hiddenDemoCount;
 internal string? DiscoveryFolderOverride {get;set;}
 internal TimeSpan DiscoveryPollInterval {get;set;}=TimeSpan.FromSeconds(1);
 internal DemoInfo? SelectedDemo=>selected;
 internal string DemoStatusText=>DemoCount();
 internal string? FieldText(string name)=>named.TryGetValue(name,out var value)&&value is TextBox box?box.Text:null;
 Func<string,DemoInfo>? inspect;
 DemoInfo? selected;
 LoaderProgress? progress;
 DispatcherTimer? ticker;
 Border? loadFill,loadTrack;
 TextBlock? loadPercent,loadStep,loadElapsed,loadTitle;
 Pressable? createButton;
 TextBlock? loadSub,loadLast,hint;
 StackPanel? summary;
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
  Background=InkB;Foreground=TextB;FontFamily=Body;FontSize=12;UseLayoutRounding=true;SnapsToDevicePixels=true;
  WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=36,ResizeBorderThickness=new(6),GlassFrameThickness=new(0,0,0,1),CornerRadius=new(0),UseAeroCaptionButtons=false});
  maxGlyph=Glyph("\uE922",10,Live(Muted));
  var grid=new Grid();grid.RowDefinitions.Add(new(){Height=new(36)});grid.RowDefinitions.Add(new());
  grid.Children.Add(TitleBar());Grid.SetRow(host,1);grid.Children.Add(host);
  frame=new Border{Background=InkB,Child=grid};Content=frame;
  SourceInitialized+=(_,_)=>RoundCorners();StateChanged+=(_,_)=>OnState();DpiChanged+=(_,_)=>OnState();PreviewKeyDown+=OnKeys;
  OpenableFiles.AcceptDrops(this,()=>!busy&&!closed&&PageName is "home" or "new" or "error" or "play" or "setup",OpenFile);
  AutoUpdater.Changed+=OnUpdateChanged;AutoUpdater.Start();
  Closed+=(_,_)=>{closed=true;AutoUpdater.Changed-=OnUpdateChanged;LeaveSetup();projectOpenCancel?.Cancel();preparationCancel?.Invoke();discovery?.Dispose();};
 }
 const string Xaml="""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <Style TargetType="TextBox">
  <Setter Property="Foreground" Value="#D4D4D4"/><Setter Property="CaretBrush" Value="White"/><Setter Property="SelectionBrush" Value="#0E70E0"/>
  <Setter Property="FontFamily" Value="Segoe UI"/><Setter Property="FontSize" Value="12"/><Setter Property="Height" Value="30"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Padding" Value="8,0"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox"><Grid>
   <Border x:Name="B" Background="#0F0F0F" BorderBrush="#333333" BorderThickness="1" CornerRadius="3"/>
   <ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="Center" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
  </Grid><ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#4A4A4A"/></Trigger>
   <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#0E70E0"/></Trigger>
   <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
  </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="ScrollBar"><Setter Property="Width" Value="8"/><Setter Property="MinWidth" Value="8"/><Setter Property="Background" Value="Transparent"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
  <Track x:Name="PART_Track" IsDirectionReversed="True"><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border x:Name="T" Background="#3A3A3A" CornerRadius="4"/><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="T" Property="Background" Value="#4C4C4C"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track>
 </ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>
""";
 [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
 // Windows 11: rounded corners, dark frame and a hairline border matching the surfaces (ignored on older systems).
 void RoundCorners()
 {
  var handle=new WindowInteropHelper(this).Handle;int dark=1,round=2,border=0x00383838;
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
 T Reg<T>(T element,string name) where T:FrameworkElement{named[name]=element;return element;}
 // The editor's buttons: filled blue for the one main action, grey for the others, flat for a row of a list.
 Pressable Button(string label,string? glyph,string name,string? hint,double height,uint? fillColor)
 {
  var primary=fillColor is not null;var bg=Live(fillColor??Raised);var border=Live(primary?0x0B5BB8:LineHi);var ink=primary?Solid(White):TextB;
  var dock=new DockPanel{Margin=new(12,0,12,0),VerticalAlignment=VerticalAlignment.Center};
  if(glyph is not null){var g=Glyph(glyph,12,ink);g.Margin=new(0,1,8,0);dock.Children.Add(g);}
  if(hint is not null){var h=Txt(hint,11,primary?Solid(White,0xC8):DimB);h.VerticalAlignment=VerticalAlignment.Center;h.Margin=new(12,0,0,0);DockPanel.SetDock(h,Dock.Right);dock.Children.Add(h);}
  dock.Children.Add(Txt(label,12,ink,primary?FontWeights.SemiBold:null));
  var p=new Pressable{Height=height,Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(3),Child=dock};
  p.Restyle=s=>{bg.Color=primary?Rgb(s.Down?0x0B5BB8:s.Hot?0x2A86F0:Accent):Rgb(s.Down?0x262626:s.Hot?RaisedHi:Raised);border.Color=s.IsKeyboardFocused?Rgb(primary?White:Accent):Rgb(primary?0x0B5BB8:LineHi);};
  return Reg(p,name);
 }
 Pressable Primary(string label,string name,string? hint=null)=>Button(label,null,name,hint,30,Accent);
 Pressable Secondary(string label,string? glyph,string name,string? hint=null,double height=30)=>Button(label,glyph,name,hint,height,null);
 Pressable Link(string label,string? glyph,string name)
 {
  var bg=Live(Raised,0);var row=new StackPanel{Orientation=Orientation.Horizontal};
  if(glyph is not null){var g=Glyph(glyph,12,MutedB);g.Margin=new(0,1,7,0);row.Children.Add(g);}
  var text=Txt(label,12,TextB);text.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(text);
  var p=new Pressable{Child=row,Background=bg,CornerRadius=new(3),Padding=new(8,4,8,5),HorizontalAlignment=HorizontalAlignment.Left};
  p.Restyle=s=>bg.Color=s.Hot||s.IsKeyboardFocused?Rgb(Raised):Rgb(Raised,0);return Reg(p,name);
 }
 static TextBlock At(TextBlock text,double left,double top,double right=0,double bottom=0){text.Margin=new(left,top,right,bottom);return text;}
 FrameworkElement TitleBar()
 {
  var bar=new Grid{Background=HeaderB};bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});bar.ColumnDefinitions.Add(new());bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};
  brand.Children.Add(Txt("Valorant Director",12,TextB,FontWeights.SemiBold));bar.Children.Add(brand);
  var row=new StackPanel{Orientation=Orientation.Horizontal};var strip=new Grid{Margin=new(20,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,Children={row}};Grid.SetColumn(strip,1);bar.Children.Add(strip);
  foreach(var (label,name,go) in new (string,string,Action)[]{("Projects","tab-projects",()=>ShowTab("projects")),("Demos","tab-demos",()=>ShowTab("demos")),("Setup","setup",ShowSetup),("Play yourself","play-yourself",()=>ShowPlay())})row.Children.Add(Tab(label,name,go,name=="play-yourself"&&!PlayYourself.Released&&PlayYourself.FindPlayer() is null));
  strip.Children.Add(tabLine);strip.Loaded+=(_,_)=>SlideLine(false);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal};Grid.SetColumn(buttons,2);
  buttons.Children.Add(Chrome(Glyph("\uE921",10,Live(Muted)),()=>WindowState=WindowState.Minimized,false,"minimize"));
  buttons.Children.Add(Chrome(maxGlyph,()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,false,"maximize"));
  buttons.Children.Add(Chrome(Glyph("\uE8BB",10,Live(Muted)),Close,true,"close"));bar.Children.Add(buttons);
  var line=new Rectangle{Height=1,Fill=DividerB,VerticalAlignment=VerticalAlignment.Bottom};Grid.SetColumnSpan(line,3);bar.Children.Add(line);
  return bar;
 }
 readonly List<(string Name,Pressable Tab,Action<bool> Mark)> tabs=[];
 // A tab for something that is not out yet is faint, has a small clock icon and does nothing.
 Pressable Tab(string label,string name,Action go,bool soon=false)
 {
  var bg=Live(Ink,0);var text=Txt(label,12,MutedB);text.VerticalAlignment=VerticalAlignment.Center;text.Margin=new(14,0,14,1);
  var on=false;var tab=new Pressable{Height=36,Background=bg,Child=text,Cursor=Cursors.Arrow};WindowChrome.SetIsHitTestVisibleInChrome(tab,true);
  if(soon)
  {
   var faint=Solid(0x5C5C5C);text.Foreground=faint;text.Margin=new(6,0,14,1);var badge=Glyph("\uE823",10,faint);badge.Margin=new(14,1,0,0);tab.Child=null;
   tab.Child=new StackPanel{Orientation=Orientation.Horizontal,Children={badge,text}};tab.Focusable=false;tab.ToolTip="Coming soon";tabs.Add((name,tab,_=>{}));return tab;
  }
  void Paint(){bg.Color=on?Rgb(Ink):tab.Hot||tab.IsKeyboardFocused?Rgb(Raised):Rgb(Ink,0);text.Foreground=on?Solid(White):tab.Hot?TextB:MutedB;}
  tab.Restyle=_=>Paint();tab.Click+=go;tabs.Add((name,tab,value=>{on=value;Paint();}));return tab;
 }
 // One line under the tabs that moves to the chosen one.
 readonly Rectangle tabLine=new(){Height=2,Width=0,Fill=AccentB,VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false,RenderTransform=new TranslateTransform()};string tabAt="";
 void SlideLine(bool moving)
 {
  if(tabs.FirstOrDefault(t=>t.Name==tabAt).Tab is not { } tab||tabLine.Parent is not Grid strip||!strip.IsLoaded){tabLine.Opacity=0;return;}
  strip.UpdateLayout();var x=tab.TranslatePoint(new(0,0),strip).X;var shift=(TranslateTransform)tabLine.RenderTransform;var glide=moving&&tabLine.Opacity==1&&Motion.On;tabLine.Opacity=1;
  if(glide){Motion.Run(shift,TranslateTransform.XProperty,x,Motion.PageMs);Motion.Run(tabLine,WidthProperty,tab.ActualWidth,Motion.PageMs);return;}
  shift.BeginAnimation(TranslateTransform.XProperty,null);shift.X=x;tabLine.BeginAnimation(WidthProperty,null);tabLine.Width=tab.ActualWidth;
 }
 // Which tab the page belongs to. A match that is loading, or a page that says why it did not, has none.
 void MarkTabs()
 {
  var here=PageName switch{"play"=>"play-yourself","setup"=>"setup","home" or "new"=>homeTab=="demos"?"tab-demos":"tab-projects",_=>""};
  foreach(var (name,tab,mark) in tabs){tab.Visibility=PageName=="loading"?Visibility.Collapsed:Visibility.Visible;named[name]=tab;mark(name==here);}
  if(tabAt==here)return;tabAt=here;SlideLine(true);
 }
 Pressable Chrome(TextBlock glyph,Action click,bool close,string name)
 {
  var bg=Live(Ink,0);var fg=(SolidColorBrush)glyph.Foreground;glyph.HorizontalAlignment=HorizontalAlignment.Center;
  var p=new Pressable{Width=46,Height=35,VerticalAlignment=VerticalAlignment.Top,Background=bg,Child=glyph,Cursor=Cursors.Arrow,Focusable=false};WindowChrome.SetIsHitTestVisibleInChrome(p,true);
  p.Restyle=s=>{bg.Color=s.Down?(close?Rgb(0x9E2318):Rgb(Raised)):s.Hot?(close?Rgb(0xC42B1C):Rgb(RaisedHi)):Rgb(Ink,0);fg.Color=s.Hot?Rgb(close?White:Text):Rgb(Muted);};
  p.Click+=click;named["chrome-"+name]=p;return p;
 }
 // ---------- navigation ----------
 // The new page fades in over the old one, from the side its tab is on.
 void Navigate(FrameworkElement next,string name)
 {
  if(name!="setup")LeaveSetup();var from=PageOrder();pageName=name;var old=host.Children.Count==0?null:host.Children[^1];if(host.IsKeyboardFocusWithin)Focus();
  if(old is null||!Motion.On){host.Children.Clear();host.Children.Add(next);MarkTabs();return;}
  while(host.Children.Count>1)host.Children.RemoveAt(0);old.IsHitTestVisible=false;
  host.Children.Add(next);MarkTabs();Motion.Enter(next,PageOrder()<from?-PageShift:PageOrder()>from?PageShift:0,()=>{if(host.Children.Contains(next))host.Children.Remove(old);});
 }
 const double PageShift=14;
 int PageOrder()=>PageName switch{"home"=>homeTab=="demos"?1:0,"new"=>1,"setup"=>2,"play"=>3,_=>4};
 internal void Present()
 {
  if(NativePlacement.Offscreen){ShowActivated=false;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.Manual;Left=NativePlacement.Left;Top=NativePlacement.Top;}
  else WindowStartupLocation=WindowStartupLocation.CenterScreen;
  Show();
  if(!NativePlacement.Offscreen)Activate();
 }
 void OnKeys(object sender,KeyEventArgs e)
 {
  var ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
  if(e.Key==Key.Escape&&preparationCancel is { } cancel){cancel();e.Handled=true;return;}
  if(busy)return;
  if(PageName=="home"&&ctrl&&e.Key==Key.N&&CanCreate){ShowNewProject(homeTab=="demos"?DemoTable.Chosen:null);e.Handled=true;}
  else if(PageName=="home"&&ctrl&&e.Key==Key.O){OpenProject(null);e.Handled=true;}
  else if(PageName=="home"&&ctrl&&e.Key==Key.P){ShowPlay();e.Handled=true;}
  else if(PageName=="home"&&ctrl&&e.Key==Key.F){homeSearchBox?.Focus();homeSearchBox?.SelectAll();e.Handled=true;}
  else if(PageName=="home"&&e.Key is Key.Up or Key.Down){var step=e.Key==Key.Up?-1:1;if(homeTab=="demos")DemoTable.Move(step);else ProjectTable.Move(step);e.Handled=true;}
  else if(PageName=="setup"&&e.Key is Key.Up or Key.Down){MoveSetup(e.Key==Key.Up?-1:1);e.Handled=true;}
  else if(PageName=="home"&&e.Key==Key.Enter&&(Keyboard.FocusedElement is TextBox or null or LoaderWindow||ProjectTable.Focused||DemoTable.Focused)){if(homeTab=="demos")DemoTable.OpenChosen();else ProjectTable.OpenChosen();e.Handled=true;}
  else if(PageName=="home"&&e.Key==Key.Escape&&homeSearch.Length>0){if(homeSearchBox is { } box)box.Text="";e.Handled=true;}
  else if(e.Key==Key.Escape&&PageName is "new" or "error" or "play" or "setup"){GoHome();e.Handled=true;}
  else if(e.Key==Key.Enter&&PageName=="play"&&Keyboard.FocusedElement is null or LoaderWindow){StartPlay();e.Handled=true;}
  else if(e.Key==Key.Enter&&PageName=="new"&&Keyboard.FocusedElement is TextBox or null or LoaderWindow){Create();e.Handled=true;}
 }
 static bool Same(string a,string b){try{return string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);}catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return false;}}
 internal void SetDemos(List<DemoInfo> list,Func<string,DemoInfo> inspector,bool navigate,DemoInfo? requested=null)
 {
  bundledDemos=list;requestedDemo=requested;liveRegistry=inspector==(Func<string,DemoInfo>)StudioLauncher.Inspect;registryDemos=liveRegistry?list:[];requestedRegistryRevision=long.MinValue;
  if(readiness is null&&(liveRegistry&&!NativePlacement.Offscreen?MatchReadiness.Live:MatchReadiness.ForChecks) is { } looked){readiness=looked;looked.Changed+=ReadinessChanged;Closed+=(_,_)=>looked.Changed-=ReadinessChanged;}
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
  if(navigate&&PageName!="error"){GoHome();if(LoaderLaunch.TakePlayRequest() is { } play)ShowPlay(play);else if(requested is null&&FirstStart.Take())ShowSetup();}
 }
 void ReadinessChanged(){if(!Dispatcher.HasShutdownStarted)_=Dispatcher.BeginInvoke(()=>{if(!closed&&!busy)RefreshDemoList();});}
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
  var merged=DemoDiscovery.Merge(actualDemos,manual,bundled);
  if(liveRegistry)
  {
   var visible=new List<DemoInfo>(merged.Count);
   hiddenDemoCount=0;
   foreach(var d in merged)
   {
    if(!Same(d.Path,ReplayPacks.Pearl.ReplayPath)&&HiddenDemos.IsHidden(d.Path,d.Sha256))hiddenDemoCount++;
    else visible.Add(d);
   }
   demos=visible;
  }
  else {hiddenDemoCount=0;demos=merged;}
  if(readiness is { } looked)demos=[..demos.Select(looked.Mark)];var anchor=selectionAnchor??selected;
  if(PageName=="new"&&anchor is not null)
   selected=anchor.Sha256 is {Length:>0} expectedSha?demos.FirstOrDefault(d=>string.Equals(d.Sha256,expectedSha,StringComparison.OrdinalIgnoreCase)):demos.FirstOrDefault(d=>Same(d.Path,anchor.Path));
  else selected=DemoDiscovery.Select(demos,anchor);
  selectionAnchor??=selected;
  if(PageName=="home")FillDemos();
  else if(PageName=="new"){FillDemoRows();FillSummary();if(newProjectCreate is not null)newProjectCreate.IsEnabled=selected?.CanStart==true;}
 }
 void GoHome(){if(busy)return;preparationCancel=null;ticker?.Stop();Navigate(BuildHome(),"home");}
 void Choose(LoaderChoice choice,string title,string? subtitle){Chosen?.Invoke(choice);ShowLoading(title,subtitle,LoaderLaunch.DefaultSteps,InitProfile.Seconds);}
 // A panel heading as in the editor: the name on the left, how many on the right.
 static Border Head(TextBlock title,TextBlock right)
 {
  var dock=new DockPanel{LastChildFill=false,Margin=new(12,0,12,0)};title.VerticalAlignment=right.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(right,Dock.Right);dock.Children.Add(title);dock.Children.Add(right);
  return new Border{Height=32,Background=HeaderB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=dock};
 }
 FrameworkElement Section(string title,out TextBlock right){right=Txt("",11.5,MutedB);return Head(Txt(title,12,TextB,FontWeights.SemiBold),right);}
 FrameworkElement Empty(string title,string text)
 {
  var stack=new StackPanel{Margin=new(0,6,0,6)};stack.Children.Add(Txt(title,12,TextB,FontWeights.SemiBold));stack.Children.Add(At(Txt(text,12,MutedB,null,560,true),0,3));return stack;
 }
 // ---------- notices: the last session's crash and the startup checks ----------
 // Above the lists, only when there is something to say: "Last session closed unexpectedly" (Open report, Copy details, Open
 // recovered copy, dismiss; marked seen when acted on or dismissed so crashes are not swallowed on quick close) and each startup
 // issue (OpenGL in red, warnings in amber). A passing PC with no crash shows nothing and the area takes no space. Startup issues
 // arrive when their checks finish (CrashReporter, StartupChecks).
 Border? noticeHost;readonly List<string> noticeIds=[];readonly Dictionary<string,string> noticeTexts=new(StringComparer.Ordinal);
 internal Task? NoticesLoading {get;private set;}
 internal IReadOnlyList<string> NoticeIds=>noticeIds;
 internal string? NoticeText(string id)=>noticeTexts.TryGetValue(id,out var t)?t:null;
 internal double NoticeHostHeight{get{noticeHost?.UpdateLayout();return noticeHost?.ActualHeight??0;}}
 void OnUpdateChanged()
 {
  if(closed||Dispatcher.HasShutdownStarted)return;
  _=Dispatcher.BeginInvoke(()=>
  {
   if(closed)return;
   if(PageName=="home"&&noticeHost is { } host)NoticesLoading=FillNoticesAsync(host);
   else if(PageName=="setup")RefreshUpdateButton();
  });
 }
 async Task FillNoticesAsync(Border target)
 {
  IReadOnlyList<StartupIssue> issues;try{issues=await StartupChecks.Issues;}catch(Exception){issues=[];}
  var checkpointStore=ProjectCheckpoints.ForApplication();
  var recovered=checkpointStore is null?Array.Empty<CheckpointSummary>():await Task.Run(()=>checkpointStore.Discover().ToArray());
  await Dispatcher.Yield(DispatcherPriority.Normal);// after Navigate has made this page current
  if(closed||noticeHost!=target||PageName!="home")return;
  foreach(var key in named.Keys.Where(k=>k.StartsWith("crash-",StringComparison.Ordinal)||k.StartsWith("startup-",StringComparison.Ordinal)||k.StartsWith("checkpoint-",StringComparison.Ordinal)||k.StartsWith("update-",StringComparison.Ordinal)).ToList())named.Remove(key);
  noticeIds.Clear();noticeTexts.Clear();var stack=new StackPanel();
  var availableUpdate=AutoUpdater.Current;
  var updating=AutoUpdater.Installing;
  if(updating||availableUpdate is not null)
  {
   var title=updating?"Updating Valorant Director":$"Update available — Valorant Director {availableUpdate!.Tag}";
   var sizeNote=availableUpdate is {SizeBytes:>0}?$" ({availableUpdate.SizeBytes/1048576d:0.0} MB)":"";
   var body=updating?(string.IsNullOrWhiteSpace(AutoUpdater.StatusText)?"Downloading update…":AutoUpdater.StatusText):$"A newer build is ready{sizeNote}. Your projects and cached maps stay safe.";
   var links=new List<Pressable>();
   if(!updating&&availableUpdate is { } readyUpdate)
   {
    var install=Link(AutoUpdater.CanSelfInstall?"Update now":"Download update","\uE896","update-install");
    install.Click+=async()=>{var err=await AutoUpdater.InstallAsync(readyUpdate);if(err is not null&&!closed)ShowTransientStatus(err,8);else if(!closed)Close();};
    var release=Link("View release","\uE8A7","update-release");
    release.Click+=()=>CrashReporter.OpenReport(readyUpdate.ReleaseUrl);
    var dismiss=Link("Dismiss",null,"update-dismiss");
    dismiss.Click+=AutoUpdater.DismissCurrent;
    links.Add(install);links.Add(release);links.Add(dismiss);
   }
   var card=Notice("update",title,body,AccentText,"\uE896",links);stack.Children.Add(card);
  }
  var checkpointGroups=recovered
   .GroupBy(c=>string.IsNullOrWhiteSpace(c.OriginalPath)?c.Name:c.OriginalPath,StringComparer.OrdinalIgnoreCase)
   .Select(g=>g.OrderByDescending(c=>c.CapturedUtc).ToArray())
   .OrderByDescending(g=>g[0].CapturedUtc);
  foreach(var group in checkpointGroups)
  {
   var checkpoint=group[0];
   var id="checkpoint-"+Path.GetFileNameWithoutExtension(checkpoint.FilePath);
   var when=checkpoint.CapturedUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm",CultureInfo.InvariantCulture);
   var body=$"{checkpoint.Name} · {when}. Open a separate recovered project to keep these unsaved changes. The original is preserved.";
   var open=Link("Open recovered copy",null,id+"-open");var discard=Link("Discard checkpoint",null,id+"-discard");
   open.Click+=()=>_=RecoverCheckpointAsync(checkpointStore!,group,open,discard);
   discard.Click+=()=>_=DiscardCheckpointAsync(checkpointStore!,group,open,discard);
   var card=Notice(id,"Unsaved project checkpoint",body,Amber,"\uE8A5",[open,discard]);stack.Children.Add(card);
  }
  if(CrashReporter.Previous is { } crash)
  {
   var when=crash.TimeUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm",CultureInfo.InvariantCulture);
   var body=$"{when} · {crash.Summary}. "+(crash.RecoveryPath is null?"":"Unsaved changes were kept in a recovered copy. ")+"A report was saved on this PC.";
   var links=new List<Pressable>{Link("Open report","","crash-open-report"),Link("Copy details","","crash-copy-details")};
   links[0].Click+=()=>{CrashReporter.MarkSeen(crash);CrashReporter.OpenReport(crash.ReportPath);};
   links[1].Click+=()=>{CrashReporter.Copy(crash.Text);FlashCopied(links[1]);};
   if(crash.RecoveryPath is { } recovery){var open=Link("Open recovered copy","","crash-open-recovery");open.Click+=()=>{CrashReporter.MarkSeen(crash);_=OpenProjectAsync(recovery);};links.Add(open);}
   var dismiss=Link("Dismiss",null,"crash-dismiss");dismiss.Click+=()=>{CrashReporter.MarkSeen(crash);CrashReporter.Previous=null;if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host);};links.Add(dismiss);
   var card=Notice("crash","Last session closed unexpectedly",body,Danger,"",links);stack.Children.Add(card);
  }
  foreach(var issue in issues)
  {
   var links=new List<Pressable>();
   if(issue.Id=="ffmpeg"){var locate=Link("Locate ffmpeg",null,"startup-ffmpeg-locate");locate.Click+=async()=>{if(await FfmpegLocator.AskAsync(this) is not { } answer||closed)return;if(answer.Found){StartupChecks.Settle("ffmpeg");if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host);}else ShowError(answer.Text,null,"Could not use ffmpeg");};links.Add(locate);}
   if(issue.Id=="card"&&Environment.ProcessPath is { } exe)
   {
    var prefer=Link("Use the faster card",null,"startup-card-prefer");
    prefer.Click+=()=>{try{PcChecks.PreferFastCard(exe);StartupChecks.Settle("card");if(noticeHost is { } host)NoticesLoading=FillNoticesAsync(host);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){ShowError("Windows did not save the choice. "+error.Message,null,"Could not save graphics preference");}};links.Add(prefer);
   }
   var card=Notice(issue.Id,issue.Title,issue.Text,issue.Blocking?Danger:Amber,issue.Blocking?"":"",links);stack.Children.Add(card);
  }
  target.Child=stack.Children.Count==0?null:stack;
 }
 async Task RecoverCheckpointAsync(ProjectCheckpoints checkpoints,IReadOnlyList<CheckpointSummary> group,Pressable open,Pressable discard)
 {
  open.IsEnabled=discard.IsEnabled=false;
  try
  {
   var path=await Task.Run(()=>{var p=checkpoints.Recover(group[0]);for(var i=1;i<group.Count;i++)try{checkpoints.Discard(group[i]);}catch(Exception){}return p;});
   if(closed)return;
   await OpenProjectAsync(path);
  }
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){ShowError("The checkpoint is still available. "+e.Message,Details(e),"Could not recover checkpoint");}
  finally{open.IsEnabled=discard.IsEnabled=true;}
 }
 async Task DiscardCheckpointAsync(ProjectCheckpoints checkpoints,IReadOnlyList<CheckpointSummary> group,Pressable open,Pressable discard)
 {
  open.IsEnabled=discard.IsEnabled=false;
  try{await Task.Run(()=>{foreach(var s in group)checkpoints.Discard(s);});if(!closed&&noticeHost is { } host)await (NoticesLoading=FillNoticesAsync(host));}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){ShowError("The checkpoint could not be discarded. "+e.Message,Details(e),"Could not discard checkpoint");}
  finally{open.IsEnabled=discard.IsEnabled=true;}
 }
 FrameworkElement Notice(string id,string title,string body,uint tone,string glyph,IReadOnlyList<Pressable> links)
 {
  noticeIds.Add(id);noticeTexts[id]=title+Environment.NewLine+body;
  var grid=new Grid{Margin=new(12,10,12,10)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());
  var icon=Glyph(glyph,14,Solid(tone));icon.VerticalAlignment=VerticalAlignment.Top;icon.Margin=new(0,2,10,0);grid.Children.Add(icon);
  var text=new StackPanel();Grid.SetColumn(text,1);grid.Children.Add(text);
  text.Children.Add(Txt(title,12,TextB,FontWeights.SemiBold));text.Children.Add(At(Txt(body,12,MutedB,null,double.PositiveInfinity,true),0,2));
  if(links.Count>0){var row=new WrapPanel{Margin=new(-8,4,0,0)};foreach(var l in links){l.Margin=new(0,0,6,0);row.Children.Add(l);}text.Children.Add(row);}
  var card=new Border{Background=PanelB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=grid};
  return Reg(card,(id=="crash"?"crash-":"startup-")+(id=="crash"?"notice":id));
 }
 // The first of the pictures that is there; none = the note.
 FrameworkElement Thumbnail(string note,params string?[] paths)
 {
  var art=new Grid{Background=Solid(Well)};var none=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(16,0,16,0)};var icon=Glyph("\uE91B",18,Solid(0x4A4A4A));icon.HorizontalAlignment=HorizontalAlignment.Center;none.Children.Add(icon);
  var words=At(Txt(note,11.5,DimB,null,double.PositiveInfinity,true),0,8);words.TextAlignment=TextAlignment.Center;none.Children.Add(words);none.Opacity=0;art.Children.Add(none);
  var image=new Image{Stretch=Stretch.UniformToFill};RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);art.Children.Add(image);_=Load();return art;
  async Task Load(){foreach(var path in paths)if(path is not null){await LoadImageAsync(image,path);if(image.Source is not null)return;}none.Opacity=1;}
 }
 static async Task LoadImageAsync(Image image,string path)
 {
  try
  {
   // Existence is checked off the UI thread too (a project on a slow share must not stall the cards).
   var bitmap=await Task.Run(()=>{if(!File.Exists(path))return null;using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=640;b.StreamSource=stream;b.EndInit();b.Freeze();return b;});
   if(bitmap is null)return;image.Source=bitmap;
  }
  catch(Exception error)when(error is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException){}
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
  if(System.Text.RegularExpressions.Regex.Match(demo.UnsupportedReason??"",@"required for ([A-Za-z0-9_]{1,64})(?:[\s.,;:]|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase) is {Success:true} match&&MapPreparationMatch.MapForCodename(match.Groups[1].Value) is { } unknownMap)
   return($"The match is read. It was played on {unknownMap.Name}, which has to be prepared once from your game.",unknownMap);
  return("The match is read. Its map has to be prepared once from your game.",null);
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
   case OpenableKind.Replay:await AddDemoAsync(path);break;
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
  if(busy||inspect is null)return;ShowTab("demos");
  if(demos.Find(d=>Same(d.Path,path)) is { } known){DemoTable.Choose(known);return;}
  busy=true;var reading=new DemoInfo(path,Path.GetFileName(path),"Reading the replay header…",[],false,null){InspectionPending=true};DemoTable.Show([reading,..demos],()=>new Border());DemoTable.Choose(reading);
  var inspector=inspect;DemoInfo info;
  try{info=await Task.Run(()=>inspector(path));}
  catch(Exception error)when(error is not OutOfMemoryException){info=new DemoInfo(path,Path.GetFileName(path),"Could not read this file",[],false,error.Message);}
  finally{busy=false;}
  if(closed)return;HiddenDemos.Unhide(info.Path,info.Sha256);if(info.NeedsRead&&liveRegistry){AutomaticReplayImport.Read(info.Path);info=AutomaticReplayImport.Update(info);}manualDemos.RemoveAll(d=>Same(d.Path,info.Path));manualDemos.Insert(0,info);if(info.CanStart)selectionAnchor=selected=info;RefreshDemoList();if(demos.Find(d=>Same(d.Path,info.Path)) is { } listed)DemoTable.Choose(listed);
 }
 // ---------- new project ----------
 void ShowNewProject(DemoInfo? demo)
 {
  if(busy)return;newProjectDemoLocked=demo is not null;selected=demo??(selected is {CanStart:true}?selected:null)??demos.FirstOrDefault(d=>d.CanStart);if(selected is null)return;selectionAnchor=selected;
  Navigate(BuildNewProject(),"new");Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{nameBox?.Focus();nameBox?.SelectAll();});
 }
 // A page with its form on the left and what it is about on the right; a title adds a heading bar with the way back.
 Grid Page(string? title,FrameworkElement body,FrameworkElement? side,double sideWidth)
 {
  var root=new Grid{Background=ContentB};root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new());root.ColumnDefinitions.Add(new());if(side is not null)root.ColumnDefinitions.Add(new(){Width=new(sideWidth)});
  if(title is not null)
  {
   var back=Link("Back","\uE72B","back");back.VerticalAlignment=VerticalAlignment.Center;back.Margin=new(4,0,8,0);back.Click+=GoHome;var name=Txt(title,12,TextB,FontWeights.SemiBold);name.VerticalAlignment=VerticalAlignment.Center;
   var bar=new Border{Height=36,Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=new DockPanel{Children={back,name}}};Grid.SetColumnSpan(bar,2);root.Children.Add(bar);
  }
  var scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};Grid.SetRow(scroll,1);root.Children.Add(scroll);
  if(side is not null){var panel=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(1,0,0,0),Padding=new(16,14,16,16),Child=new ScrollViewer{Content=side,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false}};Grid.SetRow(panel,1);Grid.SetColumn(panel,1);root.Children.Add(panel);}
  return root;
 }
 FrameworkElement BuildNewProject()
 {
  named.Clear();var store=LoaderLaunch.Store;var left=new StackPanel{MaxWidth=600,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(24,18,24,24),MinWidth=520};
  var nameField=Reg(new TextBox{Style=textBox,Text=suggestedName},"name");var folderField=Reg(new TextBox{Style=textBox,Text=store.ProjectsFolder},"folder");nameBox=nameField;folderBox=folderField;
  left.Children.Add(Field("Project name",nameField,0));
  var folderRow=new DockPanel();var pick=Secondary("Browse",null,"browse-folder");pick.Margin=new(6,0,0,0);pick.Click+=()=>PickFolder(folderField);DockPanel.SetDock(pick,Dock.Right);folderRow.Children.Add(pick);folderRow.Children.Add(folderField);
  left.Children.Add(Field("Save in",folderRow,14));hint=At(Txt("",11.5,DimB,null,double.PositiveInfinity,true),1,6);left.Children.Add(hint);
  if(newProjectDemoLocked){demoPickRows=null;demoRows.Clear();}
  else{var rows=new StackPanel();demoPickRows=rows;FillDemoRows();left.Children.Add(Field("Demo",rows,14));}
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,20,0,0)};
  var create=Primary("Create project","create","Enter");newProjectCreate=create;create.Click+=Create;buttons.Children.Add(create);
  var cancel=Secondary("Cancel",null,"cancel");cancel.Margin=new(8,0,0,0);cancel.Click+=GoHome;buttons.Children.Add(cancel);left.Children.Add(buttons);
  summary=new StackPanel();var root=Page("New project",left,summary,320);FillSummary();
  nameField.TextChanged+=(_,_)=>UpdateHint();folderField.TextChanged+=(_,_)=>UpdateHint();UpdateHint();
  return root;
 }
 async void PickFolder(TextBox field)
 {
  if(busy)return;var start=field.Text.Trim();var exists=CineProjectStore.FolderProblem(start) is null?await ExistsAsync(()=>Directory.Exists(start)):false;if(busy||PageName!="new")return;
  var d=new Microsoft.Win32.OpenFolderDialog{Title="Save the project in",InitialDirectory=exists is true?start:""};if(d.ShowDialog(this)==true)field.Text=d.FolderName;
 }
 FrameworkElement Field(string label,FrameworkElement input,double top)=>new StackPanel{Margin=new(0,top,0,0),Children={At(Txt(label,12,MutedB),1,0,0,5),input}};
 readonly List<(DemoInfo Demo,Action<bool> Set)> demoRows=[];
 void FillDemoRows()
 {
  if(demoPickRows is not { } rows)return;rows.Children.Clear();demoRows.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("demo-row-",StringComparison.Ordinal)).ToArray())named.Remove(key);
  foreach(var demo in demos.Where(d=>d.CanStart))rows.Children.Add(DemoRow(demo,rows));
  if(demos.Any(d=>!d.CanStart)){rows.Children.Add(At(Txt("Matches that are not ready yet are listed under Demos.",11.5,DimB),1,3));}
 }
 FrameworkElement DemoRow(DemoInfo demo,StackPanel rows)
 {
  if(rows.Children.Count==0)demoRows.Clear();
  var bg=Live(Ink);var border=Live(Line);var texts=new StackPanel{Margin=new(10,6,10,7),Children={Txt(demo.Title,12,TextB,FontWeights.SemiBold),At(Txt(demo.Subtitle,11.5,MutedB),0,1)}};
  var row=new Pressable{Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(3),Margin=new(0,0,0,4),Child=texts};
  // The chosen demo is filled, as a chosen camera or player is in the editor.
  void Set(bool on){bg.Color=Rgb(on?Picked:row.Hot?Header:Ink);border.Color=Rgb(row.IsKeyboardFocused?Accent:on?Picked:Line);((TextBlock)texts.Children[1]).Foreground=on?TextB:MutedB;}
  row.Restyle=p=>Set(selected==demo);row.Click+=()=>{selectionAnchor=selected=demo;foreach(var (d,set) in demoRows)set(d==demo);if(newProjectCreate is not null)newProjectCreate.IsEnabled=demo.CanStart;FillSummary();};
  demoRows.Add((demo,Set));Set(selected==demo);return Reg(row,"demo-row-"+(demoRows.Count-1));
 }
 void FillSummary()
 {
  if(summary is null)return;summary.Children.Clear();if(selected is null){summary.Children.Add(Txt("The selected replay is no longer available. Choose another ready demo.",12,MutedB,null,double.PositiveInfinity,true));return;}
  summary.Children.Add(MapPicture(selected));summary.Children.Add(Txt(selected.Title,13,TextB,FontWeights.SemiBold));summary.Children.Add(At(Txt(selected.Subtitle,12,MutedB,null,double.PositiveInfinity,true),0,2,0,10));
  foreach(var (label,value) in selected.Facts)
  {
   var row=new DockPanel{Height=26,LastChildFill=false};var v=Txt(value,12,TextB);DockPanel.SetDock(v,Dock.Right);var k=Txt(label,12,MutedB);k.VerticalAlignment=v.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(k);row.Children.Add(v);
   summary.Children.Add(new Border{BorderBrush=LineB,BorderThickness=new(0,1,0,0),Child=row});
  }
 }
 const string Taken="A project with this name already exists in this folder. Open it or pick another name.",Slow="The folder did not answer in time. Check the drive, or choose another folder.";
 static string? RuleProblem(string name,string folder)=>CineProjectStore.NameProblem(name)??CineProjectStore.FolderProblem(folder);
 // Name and folder rules are checked as you type (strings only). Whether the file already exists is asked on the thread pool,
 // 150 ms after the last keystroke, and a stale answer (the text changed meanwhile) is dropped.
 void UpdateHint()
 {
  if(nameBox is null||folderBox is null)return;
  var name=nameBox.Text.Trim();var folder=folderBox.Text.Trim();var version=++hintVersion;
  if(RuleProblem(name,folder) is { } problem){ShowHint(problem);return;}
  var target=CineProjectStore.ProjectPath(Path.GetFullPath(folder),name);ShowHint(null,target);_=CheckTakenAsync(version,target);
 }
 async Task CheckTakenAsync(int version,string target)
 {
  await Task.Delay(150);if(version!=hintVersion)return;
  var exists=await ExistsAsync(()=>File.Exists(target)||Directory.Exists(target));if(version==hintVersion&&exists is true)ShowHint(Taken);
 }
 void ShowHint(string? problem,string? target=null){if(hint is null)return;hint.Text=problem??"Saves as "+target;hint.Foreground=problem is null?DimB:DangerB;}
 // The existence check runs off the UI thread; the store's Create refuses an existing file again on the caller's side.
 async void Create()
 {
  if(nameBox is null||folderBox is null||busy)return;
  var name=nameBox.Text.Trim();var folder=folderBox.Text.Trim();
  if(RuleProblem(name,folder) is not null||selected is not {CanStart:true} demo){UpdateHint();return;}
  var target=CineProjectStore.ProjectPath(Path.GetFullPath(folder),name);bool? exists;
  busy=true;try{exists=await ExistsAsync(()=>File.Exists(target)||Directory.Exists(target));}finally{busy=false;}
  if(PageName!="new"||nameBox.Text.Trim()!=name||folderBox.Text.Trim()!=folder)return;
  if(exists is not false){hintVersion++;ShowHint(exists is null?Slow:Taken);return;}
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
  else Navigate(BuildLoading(title,subtitle??"",steps),"loading");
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
  named.Clear();stepRows.Clear();var column=new StackPanel{Width=520,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,0,24)};
  loadTitle=Txt(title,16,TextB,FontWeights.SemiBold);column.Children.Add(loadTitle);loadSub=At(Txt(subtitle,12,MutedB),0,3);column.Children.Add(loadSub);
  var numbers=new DockPanel{Margin=new(0,20,0,0),LastChildFill=false};loadPercent=Txt("0%",12,TextB,FontWeights.SemiBold);loadStep=Txt("",12,MutedB);DockPanel.SetDock(loadStep,Dock.Right);numbers.Children.Add(loadPercent);numbers.Children.Add(loadStep);column.Children.Add(numbers);
  loadTrack=new Border{Height=4,Background=RaisedB,CornerRadius=new(2),Margin=new(0,6,0,14)};loadFill=new Border{Width=0,HorizontalAlignment=HorizontalAlignment.Left,Background=AccentB,CornerRadius=new(2)};
  loadTrack.Child=loadFill;loadTrack.SizeChanged+=(_,_)=>{if(loadFill is not null&&loadTrack is not null){loadFill.BeginAnimation(WidthProperty,null);loadFill.Width=shownFraction*loadTrack.ActualWidth;}};column.Children.Add(loadTrack);
  for(var i=0;i<steps.Count;i++)column.Children.Add(StepRow(i,steps[i].Label));
  var foot=new DockPanel{Margin=new(0,14,0,0),LastChildFill=false};loadElapsed=At(Txt("0:00",12,TextB),6,0);loadLast=Txt("",11.5,DimB);DockPanel.SetDock(loadLast,Dock.Right);foot.Children.Add(Txt("Elapsed",12,MutedB));foot.Children.Add(loadElapsed);foot.Children.Add(loadLast);column.Children.Add(foot);
  if(preparationCancel is not null){var back=Secondary("Cancel opening",null,"cancel-replay-opening");back.Margin=new(0,16,0,0);back.HorizontalAlignment=HorizontalAlignment.Left;back.Click+=()=>preparationCancel?.Invoke();column.Children.Add(back);}
  return new Grid{Background=ContentB,Children={column}};
 }
 FrameworkElement StepRow(int index,string label)
 {
  var row=new DockPanel{Height=26,LastChildFill=false};var mark=Glyph("",10,DimB);mark.Width=20;var text=Txt(label,12,DimB);var time=Txt("",11.5,DimB);text.VerticalAlignment=time.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(time,Dock.Right);
  row.Children.Add(mark);row.Children.Add(text);row.Children.Add(time);var state=-1;
  stepRows.Add(()=>
  {
   if(progress is null)return;var now=index<progress.Current?2:index==progress.Current?1:0;
   if(now==2){var d=progress.Durations[index];time.Text=double.IsNaN(d)?"":d<0.05?"<0.1 s":$"{d.ToString("0.0",CultureInfo.InvariantCulture)} s";}
   if(now==state)return;state=now;mark.Text=now==2?"\uE73E":now==1?"\uE76C":"";mark.Foreground=now==2?ReadyB:TextB;text.Foreground=now==1?TextB:now==2?MutedB:DimB;text.FontWeight=now==1?FontWeights.SemiBold:FontWeights.Normal;
   if(now!=2)time.Text="";
  });
  return row;
 }
 static string Clock(double seconds){var s=Math.Max(0,(int)seconds);return $"{s/60}:{s%60:00}";}
 void Refresh()
 {
  if(progress is null||loadPercent is null||loadFill is null||loadTrack is null||loadStep is null||loadElapsed is null)return;
  var now=InitProfile.Seconds;var f=progress.Fraction(now);
  if(Math.Abs(f-shownFraction)>0.0005){shownFraction=f;Motion.Run(loadFill,WidthProperty,f*loadTrack.ActualWidth,300,60);loadPercent.Text=((int)Math.Floor(f*100+1e-9)).ToString(CultureInfo.InvariantCulture)+"%";}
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
   progress.Complete(InitProfile.Seconds);shownStep=-1;Refresh();shownFraction=1;Motion.Run(loadFill,WidthProperty,loadTrack.ActualWidth,300);loadPercent.Text="100%";
   await Task.Delay(420);
  }
  Motion.Run(frame,OpacityProperty,0,300);
  await Task.Delay(340);Close();
 }
 void FlashCopied(Pressable? button,string original="Copy details")
 {
  if(button?.Child is not Panel panel||panel.Children.OfType<TextBlock>().LastOrDefault() is not { } label)return;
  var gen=(label.Tag is int n?n:0)+1;label.Tag=gen;label.Text="Copied";
  var timer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(1500)};
  timer.Tick+=(_,_)=>{timer.Stop();if(!closed&&label.Tag is int cur&&cur==gen)label.Text=original;};
  timer.Start();
 }
 // ---------- error ----------
 internal void ShowError(string message,string? details=null,string heading="Could not open")
 {
  ticker?.Stop();busy=false;preparationCancel=null;named.Clear();ErrorText=message;
  var raw=details is null?message:message+Environment.NewLine+Environment.NewLine+details;
  ErrorDetails=CrashReporter.RedactPaths(CrashReporter.SystemSummary()+Environment.NewLine+Environment.NewLine+raw);var copied=ErrorDetails;
  var column=new StackPanel{Width=560,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,0,40)};
  var icon=Glyph("\uE783",16,DangerB);icon.Margin=new(0,2,9,0);column.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Children={icon,Txt(heading,16,TextB,FontWeights.SemiBold)}});
  column.Children.Add(new Border{Background=InkB,BorderBrush=LineB,BorderThickness=new(1),CornerRadius=new(3),Padding=new(12,9,12,10),Margin=new(0,12,0,14),Child=Txt(message,12,TextB,null,double.PositiveInfinity,true)});
  var back=Secondary("Back",null,"back","Esc");back.Click+=GoHome;
  var copy=Secondary("Copy details",null,"copy");copy.Margin=new(8,0,0,0);copy.Click+=()=>{try{Clipboard.SetText(copied);FlashCopied(copy);}catch(ExternalException){}};
  var report=Secondary("Report a bug",null,"report-bug");report.Margin=new(8,0,0,0);report.ToolTip="Opens the issue tracker in your browser. Copy details first to include them.";report.Click+=()=>CrashReporter.OpenReport(AppVersion.IssuesPage);
  column.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Children={back,copy,report}});Navigate(new Grid{Background=ContentB,Children={column}},"error");
 }
 // ---------- checks only ----------
 internal void Press(string name){if(named.TryGetValue(name,out var e)&&e is Pressable p)p.Invoke();else throw new InvalidOperationException($"No control \"{name}\" on page \"{PageName}\".");}
 internal void Hover(string name,bool hot){if(named.TryGetValue(name,out var e)&&e is Pressable p)p.ForceHot(hot);else throw new InvalidOperationException($"No control \"{name}\" on page \"{PageName}\".");}
 internal void SetField(string name,string text){if(named.TryGetValue(name,out var e)&&e is TextBox box)box.Text=text;else throw new InvalidOperationException($"No field \"{name}\" on page \"{PageName}\".");}
 internal string? HintText=>hint?.Text;
 internal static void MotionForChecks(bool on)=>Motion.ForChecks=on;
 internal void PressKey(Key key)
 {
  var source=PresentationSource.FromVisual(this)??throw new InvalidOperationException("No presentation source.");
  RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
 }
 internal string? ErrorText {get;private set;}
 internal string? ErrorDetails {get;private set;}
 internal IReadOnlyList<DemoInfo> Demos=>demos;
 internal bool Has(string name)=>named.ContainsKey(name);
 internal bool Sees(string name)=>named.TryGetValue(name,out var element)&&element.Visibility==Visibility.Visible;
 internal bool CanPress(string name)=>named.TryGetValue(name,out var element)&&element.IsEnabled;
 internal void ForceProgress(double fraction,double elapsed,string lastMark,double lastMarkSinceStart)
 {
  if(progress is null||loadFill is null||loadTrack is null||loadPercent is null||loadElapsed is null||loadLast is null||loadStep is null)throw new InvalidOperationException("Not loading.");
  ticker?.Stop();progress.Force(fraction);shownFraction=fraction;loadFill.BeginAnimation(WidthProperty,null);loadFill.Width=fraction*loadTrack.ActualWidth;
  loadPercent.Text=((int)Math.Round(fraction*100)).ToString(CultureInfo.InvariantCulture)+"%";loadElapsed.Text=Clock(elapsed);loadLast.Text=Footer(lastMark,lastMarkSinceStart);loadStep.Text=$"Step {progress.Current+1} of {progress.Steps.Count}";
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
   dc.Pop();dc.DrawRoundedRectangle(null,new Pen(Solid(Line),1),new Rect(0.5,0.5,w-1,h-1),8,8);
  }
  bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);encoder.Save(file);
 }
}
