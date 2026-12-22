using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ValorantMvm;

// Full-viewport render progress (UE5 dark theme). It dims what is under it and shows a centred card: the job, a big percentage, a wide bar
// with a moving sheen, "Frame 12 of 48" / "Sample 128 of 256", elapsed and estimated time left, the last finished frame and Cancel.
// End() turns it into a finished / cancelled / failed card with Open folder and Close. It shows only what the caller reports.
// Report/End may come from any thread; a call queued from another thread is dropped if its job has since been replaced by a new Begin.
// End() only ends a running job: before the first Begin, or a second End for the same job, it does nothing.
// Hide() while a job runs only hides the card: the job keeps running (IsRunning stays true, Report keeps updating it) and End() shows the
// result card again. While the overlay is out of the visual tree (Unloaded) its 1 s clock and looping animations stop; they restart on Loaded.
// It swallows mouse clicks over the viewport but not keys: the window's own key handlers must check IsShown (and IsRunning for Esc = cancel).
public sealed class RenderProgressOverlay : Grid
{
 public event Action? CancelRequested,OpenFolderRequested,Dismissed;
 public bool IsRunning {get;private set;}
 public bool IsShown=>Visibility==Visibility.Visible&&!hiding;
 internal bool LiveClock {get;set;}=true;// checks freeze the 1 s clock so captures show exactly the reported times
 static readonly Color Green=Color.FromRgb(76,194,90),Red=Color.FromRgb(229,83,75),Amber=Color.FromRgb(240,163,48);
 readonly Color accent;readonly Grid backdrop;readonly Border card,stripe,thumbFrame,thumbCaption;readonly TranslateTransform cardSlide=new();readonly ScaleTransform cardScale=new(1,1);
 readonly TextBlock header,title,subtitle,count,elapsedText,leftText,speedText,hint,resultGlyph,resultText,placeholderGlyph,placeholderText,thumbCaptionText;
 readonly Run percentRun,percentSign;readonly TextBlock endGlyph,noteText;readonly Image thumb;readonly StackPanel resultPanel,notePanel;
 readonly Grid track,fillHost,sheenHost;readonly Border fill;readonly Rectangle sheen;readonly TranslateTransform sheenX=new();readonly RectangleGeometry clip=new(){RadiusX=7,RadiusY=7},sheenClip=new(){RadiusX=7,RadiusY=7};
 // 0..1 sweeps the sheen across the filled part (the whole track before the first frame), 1..1.4 rests; animated forever while running
 static readonly DependencyProperty SheenPhaseProperty=DependencyProperty.Register("SheenPhase",typeof(double),typeof(RenderProgressOverlay),new PropertyMetadata(0d,(d,e)=>((RenderProgressOverlay)d).PlaceSheen()));
 readonly Button cancel,openFolder,close,retry,diagnostics;Action? retryAction,diagnosticsAction;readonly DispatcherTimer clock;readonly System.Diagnostics.Stopwatch sinceReport=new(),sinceBegin=new();
 readonly RenderEta eta=new();
 TimeSpan lastElapsed;double fraction;bool hiding,cancelRequested,reported;int generation,job;WriteableBitmap? thumbBitmap;string unitLower="frame";string? hintOverride;
 // FrameHint matches ReplaySequenceExport.RunCampathAsync / RunCoreAsync (each PNG written atomically, cancellation checked between frames,
 // committed frames kept); set Hint for an exporter with other rules.
 const string FrameHint="Each finished frame is saved as soon as it completes. Cancel keeps the frames already written.",SampleHint="Path tracing adds samples to this one image; it gets cleaner as the count rises.";
 // Line under the bar while running. Null (default) = a generic line for the reported unit (frames or samples); set it when the caller's own save/cancel rules differ.
 public string? Hint{get=>hintOverride;set{if(!Dispatcher.CheckAccess()){Dispatcher.Invoke(()=>Hint=value);return;}hintOverride=value;UpdateHint();}}
 void UpdateHint()=>hint.Text=hintOverride??(unitLower=="sample"?SampleHint:FrameHint);
 // An amber line under the hint (the Studio memory watchdog's warning as a render starts). Begin clears it; it stays on the result card.
 public string? Note{get=>notePanel.Visibility==Visibility.Visible?noteText.Text:null;set{if(!Dispatcher.CheckAccess()){Dispatcher.Invoke(()=>Note=value);return;}noteText.Text=value??"";notePanel.Visibility=string.IsNullOrEmpty(value)?Visibility.Collapsed:Visibility.Visible;}}
 internal string? NoteForChecks=>Note;
 static Brush Res(string key,Color fallback)=>Application.Current?.TryFindResource(key) as Brush??new SolidColorBrush(fallback);
 static Color ResColor(string key,Color fallback)=>Application.Current?.TryFindResource(key) is SolidColorBrush b?b.Color:fallback;
 // Singular, capitalised unit: "frame(s)" -> Frame, "sample(s)"/"spp" -> Sample; any other word loses a plural "s" (not "ss"); empty -> Frame.
 internal static string Unit(string? unit)
 {
  var u=string.IsNullOrWhiteSpace(unit)?"frame":unit.Trim().ToLowerInvariant();
  u=u switch{"frames"=>"frame","samples" or "spp"=>"sample",_=>u.Length>2&&u.EndsWith('s')&&!u.EndsWith("ss",StringComparison.Ordinal)?u[..^1]:u};
  return char.ToUpper(u[0],CultureInfo.InvariantCulture)+u[1..];
 }
 static SolidColorBrush Solid(Color c){var b=new SolidColorBrush(c);b.Freeze();return b;}
 static SolidColorBrush Solid(byte a,Color c)=>Solid(Color.FromArgb(a,c.R,c.G,c.B));
 static TextBlock Text(string text,double size,Brush brush,FontWeight? weight=null)=>new(){Text=text,FontSize=size,Foreground=brush,FontFamily=new("Segoe UI"),FontWeight=weight??FontWeights.Normal};
 static TextBlock Glyph(string glyph,double size,Brush brush)=>new(){Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=size,Foreground=brush,VerticalAlignment=VerticalAlignment.Center};
 static Button MakeButton(string glyph,string label,Style? style,Brush foreground,double minWidth)
 {
  var content=new StackPanel{Orientation=Orientation.Horizontal,Children={Glyph(glyph,12,foreground),new TextBlock{Text=label,FontSize=13,Foreground=foreground,Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center}}};
  var b=new Button{Content=content,MinWidth=minWidth,MinHeight=32,Padding=new(16,5,16,5),Margin=new(8,0,0,0),FontSize=13};if(style is not null)b.Style=style;return b;
 }
 public RenderProgressOverlay()
 {
  Visibility=Visibility.Collapsed;ClipToBounds=true;Focusable=false;Panel.SetZIndex(this,1000);accent=ResColor("Accent",Color.FromRgb(14,112,224));
  var textBrush=Res("Text",Color.FromRgb(212,212,212));var muted=Res("Muted",Color.FromRgb(140,140,140));var white=Solid(Color.FromRgb(245,245,245));
  // dimmed backdrop: flat dim plus a soft vignette; it also swallows clicks meant for the viewport underneath
  backdrop=new Grid{Children={new Border{Background=Solid(178,Color.FromRgb(5,5,6))},new Border{Background=new RadialGradientBrush(Color.FromArgb(0,0,0,0),Color.FromArgb(110,0,0,0)){RadiusX=.75,RadiusY=.75}}}};Children.Add(backdrop);
  // ---- card
  var stack=new StackPanel();
  stripe=new Border{Height=3,CornerRadius=new(7,7,0,0),Background=Solid(accent)};stack.Children.Add(stripe);
  // header: RENDERING, with a result glyph when the job ends
  endGlyph=Glyph("\uE930",14,Solid(Green));endGlyph.HorizontalAlignment=HorizontalAlignment.Center;endGlyph.Visibility=Visibility.Collapsed;
  var status=new Grid{Width=20,Height=20,Children={endGlyph}};
  header=Text("RENDERING",12.5,Solid(Color.FromRgb(90,169,255)),FontWeights.Bold);header.Margin=new(8,0,0,0);header.VerticalAlignment=VerticalAlignment.Center;
  var headRow=new StackPanel{Orientation=Orientation.Horizontal,Children={status,header}};
  stack.Children.Add(new Border{Background=Res("PanelHeader",Color.FromRgb(38,38,38)),BorderBrush=Res("Divider",Color.FromRgb(10,10,10)),BorderThickness=new(0,0,0,1),Padding=new(18,9,18,9),Child=headRow});
  // body
  var body=new StackPanel{Margin=new(24,18,24,0)};stack.Children.Add(body);
  title=Text("",21,white,FontWeights.SemiBold);title.TextTrimming=TextTrimming.CharacterEllipsis;body.Children.Add(title);
  subtitle=Text("",12.5,muted);subtitle.TextWrapping=TextWrapping.Wrap;subtitle.Margin=new(0,3,0,18);body.Children.Add(subtitle);
  var row=new Grid();row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});row.ColumnDefinitions.Add(new(){Width=new GridLength(22)});row.ColumnDefinitions.Add(new());body.Children.Add(row);
  // last finished frame (16:9)
  placeholderGlyph=Glyph("\uE714",30,Solid(Color.FromRgb(70,70,70)));placeholderGlyph.HorizontalAlignment=HorizontalAlignment.Center;
  placeholderText=Text("",11.5,Solid(Color.FromRgb(110,110,110)));placeholderText.HorizontalAlignment=HorizontalAlignment.Center;placeholderText.Margin=new(0,8,0,0);
  thumb=new Image{Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed};RenderOptions.SetBitmapScalingMode(thumb,BitmapScalingMode.HighQuality);
  thumbCaptionText=Text("Last finished frame",11,Solid(Color.FromRgb(225,225,225)));
  thumbCaption=new Border{VerticalAlignment=VerticalAlignment.Bottom,Padding=new(9,16,9,6),Visibility=Visibility.Collapsed,Child=thumbCaptionText,
   Background=new LinearGradientBrush(Color.FromArgb(0,0,0,0),Color.FromArgb(200,0,0,0),90)};
  thumbFrame=new Border{Width=288,Height=162,Background=Solid(Color.FromRgb(11,11,11)),BorderBrush=Solid(Color.FromRgb(52,52,52)),BorderThickness=new(1),CornerRadius=new(4),ClipToBounds=true,
   Child=new Grid{Children={new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={placeholderGlyph,placeholderText}},thumb,thumbCaption}}};
  row.Children.Add(thumbFrame);
  // big percentage, count and times
  var stats=new StackPanel{VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(stats,2);row.Children.Add(stats);
  var percent=new TextBlock{FontFamily=new("Segoe UI"),Foreground=white,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,LineHeight=70,Margin=new(-3,-8,0,0)};
  percentRun=new Run("0"){FontSize=72,FontWeight=FontWeights.Light};percentSign=new Run("%"){FontSize=32,FontWeight=FontWeights.Light,Foreground=muted};percent.Inlines.Add(percentRun);percent.Inlines.Add(percentSign);stats.Children.Add(percent);
  count=Text("Preparing…",16,textBrush,FontWeights.SemiBold);count.Margin=new(0,2,0,12);stats.Children.Add(count);
  TextBlock StatRow(string glyph){var t=Text("",12.5,textBrush);t.VerticalAlignment=VerticalAlignment.Center;t.Margin=new(9,0,0,0);var g=Glyph(glyph,12,muted);stats.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,5),Children={g,t}});return t;}
  elapsedText=StatRow("\uE916");leftText=StatRow("\uE823");speedText=StatRow("\uE945");
  // wide progress bar with a sheen that sweeps across the filled part
  track=new Grid{Height=14,Margin=new(0,22,0,0)};body.Children.Add(track);
  track.Children.Add(new Border{Background=Res("Field",Color.FromRgb(15,15,15)),BorderBrush=Solid(Color.FromRgb(44,44,44)),BorderThickness=new(1),CornerRadius=new(7)});
  fill=new Border{CornerRadius=new(7)};fillHost=new Grid{Clip=clip,Children={fill}};
  sheen=new Rectangle{Width=150,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false,RenderTransform=new TransformGroup{Children={new SkewTransform(-24,0),sheenX}},
   Fill=new LinearGradientBrush(new GradientStopCollection{new(Color.FromArgb(0,255,255,255),0),new(Color.FromArgb(150,255,255,255),.5),new(Color.FromArgb(0,255,255,255),1)},new Point(0,.5),new Point(1,.5))};
  fillHost.Children.Add(new Border{Height=1,VerticalAlignment=VerticalAlignment.Top,Margin=new(6,1,6,0),Background=Solid(70,Colors.White)});track.Children.Add(fillHost);
  sheenHost=new Grid{Clip=sheenClip,IsHitTestVisible=false,Children={sheen}};track.Children.Add(sheenHost);
  track.SizeChanged+=(s,e)=>{clip.BeginAnimation(RectangleGeometry.RectProperty,null);clip.Rect=new Rect(0,0,fraction*track.ActualWidth,track.ActualHeight);PlaceSheen();};
  // result / hint line
  hint=Text(FrameHint,12,muted);hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new(0,12,0,0);body.Children.Add(hint);
  var noteGlyph=Glyph("\uE7BA",13,Solid(Amber));noteGlyph.VerticalAlignment=VerticalAlignment.Top;noteGlyph.Margin=new(0,1,9,0);noteText=Text("",12.5,Solid(Amber));noteText.TextWrapping=TextWrapping.Wrap;noteText.MaxWidth=640;
  notePanel=new StackPanel{Name="RenderNote",Orientation=Orientation.Horizontal,Margin=new(0,10,0,0),Visibility=Visibility.Collapsed,Children={noteGlyph,noteText}};body.Children.Add(notePanel);
  resultGlyph=Glyph("\uE930",16,Solid(Green));resultGlyph.VerticalAlignment=VerticalAlignment.Top;resultGlyph.Margin=new(0,1,10,0);
  resultText=Text("",13,textBrush);resultText.TextWrapping=TextWrapping.Wrap;
  resultPanel=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,14,0,0),Visibility=Visibility.Collapsed,Children={resultGlyph,resultText}};body.Children.Add(resultPanel);
  // buttons
  var primary=Application.Current?.TryFindResource("Primary") as Style;
  cancel=MakeButton("\uE711","Cancel render",null,textBrush,150);openFolder=MakeButton("\uED25","Open folder",primary,Brushes.White,150);close=MakeButton("\uE8BB","Close",null,textBrush,110);
  retry=MakeButton("\uE72C","Retry",primary,Brushes.White,90);retry.Name="RenderRetry";diagnostics=MakeButton("\uE9D9","Diagnostics",null,textBrush,110);diagnostics.Name="RenderDiagnostics";
  retry.Click+=(_,_)=>RequestRetry();diagnostics.Click+=(_,_)=>RequestDiagnostics();
  retry.Visibility=diagnostics.Visibility=openFolder.Visibility=close.Visibility=Visibility.Collapsed;
  cancel.Click+=(s,e)=>RequestCancel();openFolder.Click+=(s,e)=>OpenFolderRequested?.Invoke();close.Click+=(s,e)=>{Hide();Dismissed?.Invoke();};
  stack.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(24,20,24,22),Children={diagnostics,retry,openFolder,close,cancel}});
  card=new Border{Width=720,Background=Res("Panel",Color.FromRgb(28,28,28)),BorderBrush=Solid(Color.FromRgb(58,58,58)),BorderThickness=new(1),CornerRadius=new(8),Child=stack,
   Effect=new DropShadowEffect{BlurRadius=44,ShadowDepth=12,Direction=270,Opacity=.6,Color=Colors.Black},RenderTransformOrigin=new(.5,.5),RenderTransform=new TransformGroup{Children={cardScale,cardSlide}}};
  // shrinks (never grows) to fit a small viewport
  Children.Add(new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Margin=new(24),Child=card});
  clock=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromSeconds(1)};clock.Tick+=(s,e)=>{if(IsRunning&&LiveClock)ShowTimes(Elapsed(),Remaining());};
  // a running DispatcherTimer and Forever animations would keep a removed overlay alive and ticking: park them while unloaded
  Unloaded+=(s,e)=>{clock.Stop();StopSheen();if(hiding){++generation;hiding=false;Visibility=Visibility.Collapsed;}};
  Loaded+=(s,e)=>{if(IsRunning&&IsShown)StartLoops();};
  SetState(accent,"RENDERING",null);
 }
 // ---- public API
 public void Begin(string title,string subtitle)=>Begin(title,subtitle,"Frame");
 // unit: the unit the job will Report ("Frame" for a sequence, "Sample" for a path-traced still); it sets the wording before the first Report.
 public void Begin(string title,string subtitle,string unit)
 {
  if(!Dispatcher.CheckAccess()){Dispatcher.Invoke(()=>Begin(title,subtitle,unit));return;}
  Interlocked.Increment(ref job);retryAction=diagnosticsAction=null;retry.Visibility=diagnostics.Visibility=Visibility.Collapsed;this.title.Text=title;this.subtitle.Text=subtitle;this.subtitle.Visibility=string.IsNullOrWhiteSpace(subtitle)?Visibility.Collapsed:Visibility.Visible;
  IsRunning=true;cancelRequested=false;reported=false;lastElapsed=TimeSpan.Zero;eta.Reset();unitLower=Unit(unit).ToLowerInvariant();sinceBegin.Restart();sinceReport.Reset();
  var samples=unitLower=="sample";percentRun.Text="0";percentSign.Text="%";count.Text=Preparing();ShowTimes(TimeSpan.Zero,null);
  speedText.Text=FirstSpeedText();placeholderText.Text=samples?"The still preview appears when sampling finishes":$"The first {unitLower} will appear here";
  thumb.Source=null;thumb.Visibility=thumbCaption.Visibility=Visibility.Collapsed;placeholderGlyph.Visibility=placeholderText.Visibility=Visibility.Visible;thumbBitmap=null;
  SetFraction(0,false);SetState(accent,"RENDERING",null);UpdateHint();hint.Visibility=Visibility.Visible;resultPanel.Visibility=Visibility.Collapsed;Note=null;
  cancel.Visibility=Visibility.Visible;cancel.IsEnabled=true;SetButtonLabel(cancel,"Cancel render");openFolder.Visibility=close.Visibility=Visibility.Collapsed;
  Show();StartLoops();
 }
 // remaining is retained for caller compatibility; completed-unit timings own the
 // displayed ETA so startup-biased caller estimates cannot replace calibration.
 public void Report(int done,int total,string unit,TimeSpan elapsed,TimeSpan? remaining,byte[]? lastFrameBgra,int w,int h)
 {
  var j=Volatile.Read(ref job);var small=lastFrameBgra is not null&&w>0&&h>0&&lastFrameBgra.Length>=(long)w*h*4?Thumbnail(lastFrameBgra,w,h):default;
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(()=>Apply(j,done,total,unit,elapsed,remaining,small));return;}
  Apply(j,done,total,unit,elapsed,remaining,small);
 }
 public void End(string message,bool success)=>End(message,success,true);
 // showOpenFolder=false when there is no output folder to open (e.g. a failure before anything was written).
 public void End(string message,bool success,bool showOpenFolder)
 {
  if(!Dispatcher.CheckAccess()){var j=Volatile.Read(ref job);Dispatcher.BeginInvoke(()=>{if(j==Volatile.Read(ref job))End(message,success,showOpenFolder);});return;}
  if(!IsRunning)return;lastElapsed=LiveClock?Elapsed():reported?lastElapsed:sinceBegin.Elapsed;IsRunning=false;clock.Stop();StopSheen();
  var color=success?Green:cancelRequested?Amber:Red;var word=success?"FINISHED":cancelRequested?"CANCELLED":"FAILED";var glyph=success?"\uE930":cancelRequested?"\uE7BA":"\uE783";
  if(success){percentRun.Text="100";percentSign.Text="%";SetFraction(1,true);}
  SetState(color,word,glyph);ShowTimes(lastElapsed,null);leftText.Text=success?"Done":cancelRequested?"Stopped":"Stopped early";
  resultGlyph.Text=glyph;resultGlyph.Foreground=Solid(color);resultText.Text=message;resultPanel.Visibility=Visibility.Visible;hint.Visibility=Visibility.Collapsed;
  cancel.Visibility=Visibility.Collapsed;openFolder.Visibility=showOpenFolder?Visibility.Visible:Visibility.Collapsed;close.Visibility=Visibility.Visible;
  if(!IsShown)Show();
 }
 internal int JobGeneration=>Volatile.Read(ref job);
 internal bool RetryAvailable=>retry.Visibility==Visibility.Visible&&retry.IsEnabled;
 internal bool DiagnosticsAvailable=>diagnostics.Visibility==Visibility.Visible&&diagnostics.IsEnabled;
 internal void SetFailureActions(int expectedJob,Action? retry,Action? diagnostics)
 {
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(()=>SetFailureActions(expectedJob,retry,diagnostics));return;}
  if(expectedJob!=job||IsRunning)return;
  Action Guard(Action action,bool consume)=>()=>{if(expectedJob!=job||IsRunning)return;if(consume){if(retryAction is null)return;retryAction=null;this.retry.IsEnabled=false;}action();};
  retryAction=retry is null?null:Guard(retry,true);diagnosticsAction=diagnostics is null?null:Guard(diagnostics,false);
  this.retry.Visibility=retry is null?Visibility.Collapsed:Visibility.Visible;this.retry.IsEnabled=retry is not null;
  this.diagnostics.Visibility=diagnostics is null?Visibility.Collapsed:Visibility.Visible;this.diagnostics.IsEnabled=diagnostics is not null;
 }
 internal Action FailureActionForChecks(bool retry)=>(retry?retryAction:diagnosticsAction)??(()=>{});
 public void RequestRetry(){if(!Dispatcher.CheckAccess()){var j=JobGeneration;Dispatcher.BeginInvoke(()=>{if(j==job)RequestRetry();});return;}if(!IsRunning)retryAction?.Invoke();}
 public void RequestDiagnostics(){if(!Dispatcher.CheckAccess()){var j=JobGeneration;Dispatcher.BeginInvoke(()=>{if(j==job)RequestDiagnostics();});return;}if(!IsRunning)diagnosticsAction?.Invoke();}
 public void Hide()
 {
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(Hide);return;}
  if(Visibility!=Visibility.Visible||hiding)return;hiding=true;var gen=++generation;clock.Stop();
  var ease=new CubicEase{EasingMode=EasingMode.EaseIn};var d=new Duration(TimeSpan.FromMilliseconds(190));
  var fade=new DoubleAnimation(0,d){EasingFunction=ease};fade.Completed+=(s,e)=>{if(gen!=generation)return;hiding=false;Visibility=Visibility.Collapsed;StopSheen();};
  backdrop.BeginAnimation(OpacityProperty,new DoubleAnimation(0,d){EasingFunction=ease});card.BeginAnimation(OpacityProperty,fade);
  cardSlide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(18,d){EasingFunction=ease});cardScale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(.985,d){EasingFunction=ease});cardScale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.985,d){EasingFunction=ease});
 }
 // ---- checks
 internal string PercentForChecks=>percentRun.Text+percentSign.Text;internal string CountForChecks=>count.Text;internal string HeaderForChecks=>header.Text;
 internal string ElapsedForChecks=>elapsedText.Text;internal string LeftForChecks=>leftText.Text;internal string SpeedForChecks=>speedText.Text;internal string ResultForChecks=>resultText.Text;
 internal double FillWidthForChecks=>clip.Rect.Width;internal double FillFractionForChecks=>track.ActualWidth<=0?0:clip.Rect.Width/track.ActualWidth;internal bool ThumbnailShownForChecks=>thumb.Visibility==Visibility.Visible&&thumb.Source is not null;
 internal Button CancelForChecks=>cancel;internal Button OpenFolderForChecks=>openFolder;internal Button CloseForChecks=>close;internal FrameworkElement CardForChecks=>card;internal FrameworkElement BackdropForChecks=>backdrop;
 internal bool ClockRunningForChecks=>clock.IsEnabled;internal bool LoopingForChecks=>HasAnimatedProperties;
 internal double CardOpacityForChecks=>card.Opacity;internal string HintForChecks=>hint.Text;internal string PlaceholderForChecks=>placeholderText.Text;internal Color AccentForChecks=>accent;internal bool CardSettledForChecks=>card.Opacity==1&&backdrop.Opacity==1&&cardSlide.Y==0&&cardScale.ScaleX==1&&cardScale.ScaleY==1;
 // ---- internals
 string FirstSpeedText()=>"Calibrating "+unitLower+" speed…";
 string Preparing()=>unitLower=="sample"?"Preparing the first samples…":$"Preparing the first {unitLower}…";
 void Apply(int forJob,int done,int total,string unit,TimeSpan elapsed,TimeSpan? remaining,(byte[] Pixels,int W,int H) small)
 {
  // total<=0: the caller does not know the total (yet). Indeterminate: no percentage, empty bar with the waiting sheen; never 100%.
  if(!IsRunning||forJob!=job)return;var known=total>0;done=known?Math.Clamp(done,0,total):Math.Max(0,done);reported=true;
  var u=Unit(unit);if(unitLower!=u.ToLowerInvariant())eta.Reset();unitLower=u.ToLowerInvariant();UpdateHint();
  percentRun.Text=known?((int)Math.Floor(done*100d/total)).ToString(CultureInfo.InvariantCulture):"–";percentSign.Text=known?"%":"";
  count.Text=known?string.Create(CultureInfo.InvariantCulture,$"{u} {done:N0} of {total:N0}"):done>0?string.Create(CultureInfo.InvariantCulture,$"{u} {done:N0} · total not known yet"):Preparing();
  lastElapsed=elapsed<TimeSpan.Zero?TimeSpan.Zero:elapsed;eta.Observe(done,total,lastElapsed);sinceReport.Restart();ShowTimes(lastElapsed,eta.Remaining(lastElapsed));
  speedText.Text=eta.SecondsPerUnit is { } seconds?Speed(seconds,unitLower):FirstSpeedText();
  SetFraction(known?done/(double)total:0,true);
  if(small.Pixels is { } pixels)
  {
   if(thumbBitmap is null||thumbBitmap.PixelWidth!=small.W||thumbBitmap.PixelHeight!=small.H)thumbBitmap=new WriteableBitmap(small.W,small.H,96,96,PixelFormats.Bgra32,null);
   thumbBitmap.WritePixels(new Int32Rect(0,0,small.W,small.H),pixels,small.W*4,0);thumb.Source=thumbBitmap;thumb.Visibility=thumbCaption.Visibility=Visibility.Visible;placeholderGlyph.Visibility=placeholderText.Visibility=Visibility.Collapsed;
   thumbCaptionText.Text=unitLower=="sample"?string.Create(CultureInfo.InvariantCulture,$"Current image · {done:N0} samples"):string.Create(CultureInfo.InvariantCulture,$"Last finished {unitLower} · {done:N0}");
  }
 }
 TimeSpan Elapsed()=>reported?lastElapsed+sinceReport.Elapsed:sinceBegin.Elapsed;
 TimeSpan? Remaining()=>eta.Remaining(Elapsed());
 void ShowTimes(TimeSpan elapsed,TimeSpan? remaining){elapsedText.Text="Elapsed "+Clock(elapsed);leftText.Text=remaining is { } r?Left(r):"Calibrating time left…";}
 static string Clock(TimeSpan t)=>t.TotalHours>=1?string.Create(CultureInfo.InvariantCulture,$"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"):string.Create(CultureInfo.InvariantCulture,$"{t.Minutes}:{t.Seconds:00}");
 internal static string Speed(double secondsEach,string unit)
 {
  if(secondsEach<1){var rate=1/secondsEach;return rate>=10?string.Create(CultureInfo.InvariantCulture,$"{rate:0} {unit}s per second"):string.Create(CultureInfo.InvariantCulture,$"{rate:0.0} {unit}s per second");}
  if(secondsEach<10)return string.Create(CultureInfo.InvariantCulture,$"{secondsEach:0.0} s per {unit}");
  var s=(long)Math.Round(secondsEach);return s<60?$"{s} s per {unit}":s%60==0?$"{s/60} min per {unit}":$"{s/60} min {s%60} s per {unit}";
 }
 internal static string Left(TimeSpan t)
 {
  var s=(long)Math.Ceiling(t.TotalSeconds);if(s<=0)return "Almost done";
  return s<60?$"About {s} s left":s<600?(s%60==0?$"About {s/60} min left":$"About {s/60} min {s%60} s left"):s<3600?$"About {(long)Math.Round(s/60d)} min left":$"About {s/3600} h {s%3600/60:00} min left";
 }
 // Same as clicking Cancel (e.g. for an Esc binding while rendering). Raises CancelRequested once per job.
 public void RequestCancel(){if(!IsRunning||cancelRequested)return;cancelRequested=true;cancel.IsEnabled=false;SetButtonLabel(cancel,"Cancelling…");SetState(Amber,"CANCELLING",null);CancelRequested?.Invoke();}
 static void SetButtonLabel(Button b,string label){if(b.Content is StackPanel p&&p.Children.Count>1&&p.Children[1] is TextBlock t)t.Text=label;}
 void SetState(Color color,string word,string? glyph)
 {
  header.Text=word;header.Foreground=Solid(Color.FromRgb((byte)Math.Min(255,color.R+(255-color.R)*.35),(byte)Math.Min(255,color.G+(255-color.G)*.35),(byte)Math.Min(255,color.B+(255-color.B)*.35)));
  stripe.Background=Solid(color);
  var light=Color.FromRgb((byte)Math.Min(255,color.R+40),(byte)Math.Min(255,color.G+40),(byte)Math.Min(255,color.B+40));
  fill.Background=new LinearGradientBrush(light,color,90);
  if(glyph is null)endGlyph.Visibility=Visibility.Collapsed;
  else{endGlyph.Text=glyph;endGlyph.Foreground=Solid(color);endGlyph.Visibility=Visibility.Visible;}
 }
 void SetFraction(double value,bool animate)
 {
  fraction=Math.Clamp(value,0,1);var target=new Rect(0,0,fraction*Math.Max(0,track.ActualWidth),Math.Max(0,track.ActualHeight));
  if(!animate||!IsLoaded||track.ActualWidth<=0){clip.BeginAnimation(RectangleGeometry.RectProperty,null);clip.Rect=target;return;}
  clip.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(target,new Duration(TimeSpan.FromMilliseconds(260))){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
 }
 void Show()
 {
  var gen=++generation;hiding=false;var wasVisible=Visibility==Visibility.Visible;
  if(!wasVisible){backdrop.Opacity=card.Opacity=0;cardSlide.Y=28;cardScale.ScaleX=cardScale.ScaleY=.97;}// start values, so no frame is drawn fully opaque before the first animation tick
  Visibility=Visibility.Visible;
  var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
  backdrop.BeginAnimation(OpacityProperty,new DoubleAnimation(wasVisible?backdrop.Opacity:0,1,new Duration(TimeSpan.FromMilliseconds(220))));
  card.BeginAnimation(OpacityProperty,new DoubleAnimation(wasVisible?card.Opacity:0,1,new Duration(TimeSpan.FromMilliseconds(260))));
  cardSlide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(wasVisible?cardSlide.Y:28,0,new Duration(TimeSpan.FromMilliseconds(340))){EasingFunction=ease});
  cardScale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(wasVisible?cardScale.ScaleX:.97,1,new Duration(TimeSpan.FromMilliseconds(340))){EasingFunction=ease});
  cardScale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(wasVisible?cardScale.ScaleY:.97,1,new Duration(TimeSpan.FromMilliseconds(340))){EasingFunction=ease});
  _=gen;
 }
 // the 1 s clock and the Forever sheen run only while loaded (Loaded restarts them), so an overlay never in a tree never ticks
 void StartLoops(){if(!IsLoaded)return;StartSheen();if(LiveClock)clock.Start();}
 void StartSheen(){sheen.Visibility=Visibility.Visible;BeginAnimation(SheenPhaseProperty,new DoubleAnimation(0,1.4,new Duration(TimeSpan.FromMilliseconds(2100))){RepeatBehavior=RepeatBehavior.Forever});}
 void StopSheen(){BeginAnimation(SheenPhaseProperty,null);sheen.Visibility=Visibility.Collapsed;}
 internal void SheenPhaseForChecks(double phase){BeginAnimation(SheenPhaseProperty,null);SetValue(SheenPhaseProperty,phase);}internal void RestartSheenForChecks()=>StartSheen();
 internal (double X,double Visible) SheenForChecks=>(sheenX.X,sheenClip.Rect.Width);
 void PlaceSheen()
 {
  var tw=track.ActualWidth;if(tw<=0)return;var waiting=IsRunning&&fraction<=0;var visible=waiting?tw:clip.Rect.Width;
  sheenClip.Rect=new Rect(0,0,Math.Max(0,visible),track.ActualHeight);sheen.Opacity=waiting?.5:1;
  var p=(double)GetValue(SheenPhaseProperty);var eased=p>=1?1:.5-Math.Cos(Math.PI*p)/2;sheenX.X=-sheen.Width-12+eased*(visible+sheen.Width+24);
 }
 // Box-filtered thumbnail (at most 320 x 180) built on the caller's thread so a 4K frame never stalls the UI.
 static (byte[] Pixels,int W,int H) Thumbnail(byte[] src,int w,int h)
 {
  var tw=Math.Min(320,w);var th=Math.Max(1,(int)Math.Round(tw*(double)h/w));if(th>180){th=180;tw=Math.Max(1,(int)Math.Round(180d*w/h));}
  var dst=new byte[tw*th*4];const int n=3;
  for(var y=0;y<th;y++)for(var x=0;x<tw;x++)
  {
   int b=0,g=0,r=0;
   for(var j=0;j<n;j++)for(var i=0;i<n;i++){var sx=Math.Min(w-1,(int)((x+(i+.5)/n)*w/tw));var sy=Math.Min(h-1,(int)((y+(j+.5)/n)*h/th));var k=(sy*w+sx)*4;b+=src[k];g+=src[k+1];r+=src[k+2];}
   var o=(y*tw+x)*4;dst[o]=(byte)(b/(n*n));dst[o+1]=(byte)(g/(n*n));dst[o+2]=(byte)(r/(n*n));dst[o+3]=255;
  }
  return(dst,tw,th);
 }
}
