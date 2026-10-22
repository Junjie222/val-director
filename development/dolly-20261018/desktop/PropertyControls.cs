using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantMvm;

// Property-editor building blocks shared by the studio panels (UE Details / Blender Properties style): a fixed label column,
// collapsible sections and value fields that are dragged or typed into. Fields never steal Space or other studio shortcuts
// unless a text box is being edited.
static class Props
{
 internal const double LabelWidth=96;
 internal static Brush Ink(string key,uint fallback)=>Application.Current?.TryFindResource(key) as Brush??TimelineInk.B(fallback);
 internal static Brush Text=>Ink("Text",0xFFD4D4D4);internal static Brush Muted=>Ink("Muted",0xFF8C8C8C);
 internal static TextBlock Label(string text,bool muted=false,double size=11.5)=>new(){Text=text,Foreground=muted?Muted:Text,FontSize=size,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
 internal static TextBlock Note(string text){var t=Label(text,true,10.5);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.Margin=new(LabelWidth,0,0,6);return t;}
 // A collapsible category. The body is a plain StackPanel of rows. `summary` is the one-line readout shown while the section is
 // collapsed; `reset` puts the section's values back and its button appears only while `modified` says something differs.
 internal static StackPanel Section(Panel parent,string title,bool open=true,string? name=null,Func<string>? summary=null,Action? reset=null,Func<bool>? modified=null)
 {
  var body=new StackPanel{Margin=new(0,2,0,2)};var header=new SectionHeader(title,name,summary,reset,modified);var e=new Expander{Header=header,IsExpanded=open,Content=body,Margin=new(0,0,0,1)};if(name is not null)e.Name=name;header.Attach(e);parent.Children.Add(e);return body;
 }
 // Every section header under `root` re-reads its readout and reset state.
 internal static void RefreshHeaders(DependencyObject root){foreach(var h in Logical(root).OfType<Expander>().Select(e=>e.Header).OfType<SectionHeader>())h.Update();}
 internal static IEnumerable<DependencyObject> Logical(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Logical(child))yield return nested;}
 // The label a row, toggle or command is found by in the Properties search.
 internal static readonly DependencyProperty SearchLabelProperty=DependencyProperty.RegisterAttached("SearchLabel",typeof(string),typeof(Props),new PropertyMetadata(null));
 internal static string? SearchLabel(DependencyObject d)=>(string?)d.GetValue(SearchLabelProperty);
 internal static Grid Row(Panel parent,string label,UIElement control,string? tip=null)
 {
  var grid=new Grid{Margin=new(0,2,0,2),MinHeight=24};grid.ColumnDefinitions.Add(new(){Width=new GridLength(LabelWidth)});grid.ColumnDefinitions.Add(new());grid.SetValue(SearchLabelProperty,label);
  var text=Label(label,true);text.Margin=new(0,0,8,0);text.TextAlignment=TextAlignment.Right;text.HorizontalAlignment=HorizontalAlignment.Stretch;if(tip is not null){text.ToolTip=tip;if(control is FrameworkElement fe&&fe.ToolTip is null)fe.ToolTip=tip;}
  grid.Children.Add(text);Grid.SetColumn(control,1);grid.Children.Add(control);parent.Children.Add(grid);if(control is FrameworkElement f)AutomationProperties.SetName(f,label);
  void Dim()=>text.Opacity=control.IsEnabled?1:.45;control.IsEnabledChanged+=(s,e)=>Dim();Dim();return grid;
 }
 internal static CheckBox Toggle(Panel parent,string label,string name,Action<bool> changed,string? tip=null)
 {
  var box=new CheckBox{Name=name,Content=label,Margin=new(LabelWidth,3,0,3),ToolTip=tip,Focusable=false};box.SetValue(SearchLabelProperty,label);box.Checked+=(s,e)=>changed(true);box.Unchecked+=(s,e)=>changed(false);parent.Children.Add(box);return box;
 }
 // Briefly outlines an element the search jumped to.
 internal static void Flash(FrameworkElement target)
 {
  var layer=System.Windows.Documents.AdornerLayer.GetAdornerLayer(target);if(layer is null)return;var adorner=new FlashAdorner(target);layer.Add(adorner);
  var fade=new System.Windows.Media.Animation.DoubleAnimation(1,0,new Duration(TimeSpan.FromMilliseconds(1400))){BeginTime=TimeSpan.FromMilliseconds(500)};fade.Completed+=(s,e)=>layer.Remove(adorner);adorner.BeginAnimation(UIElement.OpacityProperty,fade);
 }
 sealed class FlashAdorner(UIElement target):System.Windows.Documents.Adorner(target)
 {
  protected override void OnRender(DrawingContext dc){var r=new Rect(AdornedElement.RenderSize);r.Inflate(2,1);dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(46,14,112,224)),new Pen(new SolidColorBrush(Color.FromRgb(14,112,224)),1.5),r,3,3);}
 }
 internal static Button Command(string label,string name,Action action,string? tip=null)
 {var b=new Button{Name=name,Content=label,Padding=new(8,3,8,3),Margin=new(0,0,4,0),ToolTip=tip,Focusable=false};b.SetValue(SearchLabelProperty,label);b.Click+=(s,e)=>action();return b;}
 // A row of equal buttons aligned with the value column.
 internal static UniformGrid Buttons(Panel parent,params Button[] buttons){var g=new UniformGrid{Rows=1,Margin=new(LabelWidth,2,0,4)};foreach(var b in buttons){b.Margin=new(0,0,3,0);b.Padding=new(2,3,2,3);b.FontSize=11.5;g.Children.Add(b);}parent.Children.Add(g);return g;}
 internal static ComboBox Choice(string name,string[] items,Action<int> changed){var c=new ComboBox{Name=name,ItemsSource=items,Focusable=false};c.SelectionChanged+=(s,e)=>{if(c.SelectedIndex>=0)changed(c.SelectedIndex);};return c;}
 internal static string Number(double v,int decimals)=>v.ToString("F"+decimals,CultureInfo.InvariantCulture);
}

// Section header: title, a muted one-line readout while collapsed, and a reset button while the section differs from its defaults.
// ToString() is the title, so code that reads Expander.Header as text keeps working.
sealed class SectionHeader : Grid
{
 readonly Func<string>? summary;readonly Func<bool>? modified;readonly TextBlock readout;readonly Button? reset;Expander? owner;
 public string Title {get;}
 internal string Readout=>readout.Visibility==Visibility.Visible?readout.Text:"";
 internal Button? ResetButton=>reset;
 public SectionHeader(string title,string? name,Func<string>? summary,Action? reset,Func<bool>? modified)
 {
  Title=title;this.summary=summary;this.modified=modified;Background=Brushes.Transparent;ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new());ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center});
  readout=new TextBlock{FontWeight=FontWeights.Normal,FontSize=11,Foreground=Props.Muted,Margin=new(10,0,6,0),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed};
  if(name is not null)readout.Name=name+"Readout";SetColumn(readout,1);Children.Add(readout);
  if(reset is not null)
  {
   var b=new Button{Content=new TextBlock{Text="\uE7A7",FontFamily=new("Segoe MDL2 Assets"),FontSize=11},ToolTip="Reset "+title,Focusable=false,Padding=new(5,1,5,1),Margin=new(0,-3,-2,-3),MinHeight=0,Visibility=Visibility.Collapsed,Cursor=System.Windows.Input.Cursors.Hand};
   if(name is not null)b.Name=name+"Reset";b.Style=Application.Current?.TryFindResource("Tool") as Style;b.Click+=(s,e)=>{reset();e.Handled=true;Update();};AutomationProperties.SetName(b,"Reset "+title);SetColumn(b,2);Children.Add(b);this.reset=b;
  }
 }
 internal void Attach(Expander e){owner=e;e.Expanded+=(s,a)=>{if(a.OriginalSource==e)Update();};e.Collapsed+=(s,a)=>{if(a.OriginalSource==e)Update();};Update();}
 internal void Update()
 {
  var collapsed=owner is {IsExpanded:false};var text=collapsed&&summary is not null?summary():"";if(readout.Text!=text)readout.Text=text;readout.Visibility=text.Length>0?Visibility.Visible:Visibility.Collapsed;
  if(reset is not null)reset.Visibility=modified?.Invoke()==true?Visibility.Visible:Visibility.Collapsed;
 }
 public override string ToString()=>Title;
}

// A numeric field shown as a filled bar: drag left/right to change it (Shift = fine, Ctrl = snap to whole steps), click to type.
// Typed text is a draft until Enter or focus leaves; an out-of-range entry stays highlighted and is never applied.
sealed class ValueField : Grid
{
 readonly Bar bar;readonly TextBox box=new(){Visibility=Visibility.Collapsed,TextAlignment=TextAlignment.Center,Padding=new(2,0,2,0),Margin=new(0),MinHeight=22,FontSize=11.5};
 readonly double min,max,step;readonly int decimals;readonly string unit;double value;bool editing;
 public event Action<double>? ValueChanged;
 public double Value=>value;public bool IsEditing=>editing;public double Minimum=>min;public double Maximum=>max;
 public string? Error {get;private set;}
 public ValueField(string name,double min,double max,double step,int decimals,string unit="")
 {
  Name=name;this.min=min;this.max=max;this.step=step;this.decimals=decimals;this.unit=unit;Height=22;
  bar=new Bar(this);Children.Add(bar);Children.Add(box);box.Name=name+"Value";
  box.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitText();e.Handled=true;}else if(e.Key==Key.Escape){Cancel();e.Handled=true;}};box.LostKeyboardFocus+=(s,e)=>{if(editing&&!CommitText())Cancel();};
  AutomationProperties.SetName(this,name);IsEnabledChanged+=(s,e)=>bar.InvalidateVisual();
 }
 // A unit ending in "/" is a prefix (f/2.8); every other unit follows the number.
 public string Display=>unit.EndsWith('/')?unit+Props.Number(value,decimals):Props.Number(value,decimals)+(unit.Length>0?" "+unit:"");
 // Model -> view, without raising ValueChanged.
 public void SetValue(double v){if(!double.IsFinite(v))return;var c=Math.Clamp(v,min,max);if(c==value&&!editing)return;value=c;bar.InvalidateVisual();}
 void Apply(double v,bool snap=true){v=Math.Clamp(v,min,max);if(snap&&step>0)v=Math.Round(Math.Round(v/step)*step,Math.Max(decimals,6));v=Math.Clamp(v,min,max);if(v==value)return;value=v;bar.InvalidateVisual();ValueChanged?.Invoke(v);}
 public void BeginEdit(){if(editing)return;editing=true;Error=null;box.BorderBrush=null;box.Text=Props.Number(value,Math.Max(decimals,1));box.Visibility=Visibility.Visible;bar.Visibility=Visibility.Hidden;box.Focus();box.SelectAll();}
 // Typed entry: returns false (and keeps the draft highlighted) when it is not a number inside the range.
 public bool TypeForChecks(string text){BeginEdit();box.Text=text;return CommitText();}
 public bool CommitText()
 {
  if(!editing)return Error is null;
  var typed=box.Text.Trim().TrimEnd('%','°');if(unit.Length>0)typed=typed.Replace(unit,"");
  if(!double.TryParse(typed.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)||!double.IsFinite(v)||v<min||v>max)
  {Error=string.Create(CultureInfo.InvariantCulture,$"Enter a number from {min} to {max}.");box.BorderBrush=Brushes.IndianRed;box.ToolTip=Error;return false;}
  Error=null;box.ToolTip=null;End();Apply(v,false);return true;
 }
 public bool CommitPending()=>!editing||CommitText();
 public void Cancel(){Error=null;End();}
 void End(){editing=false;box.Visibility=Visibility.Collapsed;bar.Visibility=Visibility.Visible;if(box.IsKeyboardFocusWithin)Keyboard.ClearFocus();}
 sealed class Bar:FrameworkElement
 {
  readonly ValueField owner;Point down;double downValue;bool dragging,pressed;
  public Bar(ValueField owner){this.owner=owner;Cursor=Cursors.SizeWE;Focusable=false;}
  protected override void OnRender(DrawingContext dc)
  {
   // Disabled (e.g. Compensation while auto exposure is off): flat, grey fill and dim text, so it reads as unavailable.
   var w=ActualWidth;var h=ActualHeight;var on=owner.IsEnabled;var hover=on&&(IsMouseOver||dragging);dc.DrawRoundedRectangle(TimelineInk.B(!on?0xFF181818u:hover?0xFF1A1A1Au:0xFF121212u),TimelineInk.P(!on?0xFF262626u:hover?0xFF4A4A4Au:0xFF2E2E2Eu,1),new Rect(.5,.5,Math.Max(0,w-1),Math.Max(0,h-1)),3,3);
   var t=owner.max>owner.min?(owner.value-owner.min)/(owner.max-owner.min):0;var zero=owner.min<0&&owner.max>0?-owner.min/(owner.max-owner.min):0;
   var a=Math.Min(t,zero)*w;var b=Math.Max(t,zero)*w;if(b-a>.5){dc.PushClip(new RectangleGeometry(new Rect(1,1,Math.Max(0,w-2),Math.Max(0,h-2)),2,2));dc.DrawRectangle(TimelineInk.B(!on?0xFF303438u:hover?0xFF2F5B8Cu:0xFF27496Fu),null,new Rect(a,1,b-a,h-2));dc.Pop();}
   var text=new FormattedText(owner.Display,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,TimelineInk.Ui,11.5,TimelineInk.B(on?0xFFE6E6E6u:0xFF6E6E6Eu),VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(text,new Point(Math.Round((w-text.Width)/2),Math.Round((h-text.Height)/2)));
  }
  protected override void OnMouseEnter(MouseEventArgs e){base.OnMouseEnter(e);InvalidateVisual();}
  protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);InvalidateVisual();}
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);down=e.GetPosition(this);downValue=owner.value;pressed=true;dragging=false;CaptureMouse();e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e)
  {
   base.OnMouseMove(e);if(!pressed||e.LeftButton!=MouseButtonState.Pressed)return;var p=e.GetPosition(this);var dx=p.X-down.X;if(!dragging&&Math.Abs(dx)<3)return;dragging=true;
   var fine=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?.1:1;var v=downValue+dx/Math.Max(40,ActualWidth)*(owner.max-owner.min)*fine;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&owner.step>0)v=Math.Round(v/(owner.step*10))*owner.step*10;owner.Apply(v);
  }
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);if(!pressed)return;pressed=false;ReleaseMouseCapture();if(!dragging)owner.BeginEdit();dragging=false;InvalidateVisual();e.Handled=true;}
  protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);pressed=false;dragging=false;InvalidateVisual();}
 }
}

// Colour field: swatch + hex. Clicking opens a picker with a saturation/value square, a hue strip, hex entry and a few presets.
sealed class ColorField : Grid
{
 readonly Border swatch=new(){Width=34,Height=18,CornerRadius=new(3),BorderThickness=new(1),BorderBrush=TimelineInk.B(0xFF2E2E2E),Margin=new(0,0,6,0)};
 readonly TextBox hex=new(){Margin=new(0),FontSize=11.5,MinHeight=22};readonly Popup popup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom};
 readonly HsvSquare square;readonly HueStrip hue;double h,s,v;Color color;bool updating;
 public event Action<Color>? ColorChanged;
 public Color Value=>color;
 public ColorField(string name,(string Name,Color Color)[] presets)
 {
  Name=name;ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new());Height=22;
  var button=new Button{Content=swatch,Padding=new(0),Margin=new(0),Focusable=false,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,MinHeight=22,ToolTip="Open the colour picker"};Children.Add(button);
  hex.Name=name+"Hex";Grid.SetColumn(hex,1);Children.Add(hex);hex.KeyDown+=(o,e)=>{if(e.Key==Key.Enter){CommitHex();Keyboard.ClearFocus();e.Handled=true;}else if(e.Key==Key.Escape){Show();Keyboard.ClearFocus();e.Handled=true;}};hex.LostKeyboardFocus+=(o,e)=>CommitHex();
  square=new HsvSquare(this){Width=200,Height=140};hue=new HueStrip(this){Width=200,Height=14,Margin=new(0,8,0,8)};
  var presetRow=new WrapPanel{Width=200};foreach(var p in presets){var c=p.Color;var b=new Button{Width=30,Height=20,Padding=new(0),Margin=new(0,0,4,4),Focusable=false,ToolTip=p.Name,Background=new SolidColorBrush(c),BorderBrush=TimelineInk.B(0xFF111111),Content=null};b.Click+=(o,e)=>SetFromUser(c);presetRow.Children.Add(b);}
  popup.Child=new Border{Background=TimelineInk.B(0xFF202020),BorderBrush=TimelineInk.B(0xFF3A3A3A),BorderThickness=new(1),CornerRadius=new(4),Padding=new(10),Child=new StackPanel{Children={square,hue,presetRow}}};popup.PlacementTarget=this;
  button.Click+=(o,e)=>popup.IsOpen=!popup.IsOpen;
 }
 public void SetValue(Color c){if(c==color)return;color=c;(h,s,v)=ToHsv(c);Show();}
 internal void SetFromUser(Color c){if(c==color)return;color=c;(h,s,v)=ToHsv(c);Show();ColorChanged?.Invoke(c);}
 internal bool TypeForChecks(string text){hex.Text=text;return CommitHex();}
 bool CommitHex()
 {
  if(updating)return true;var t=hex.Text.Trim().TrimStart('#');
  if(t.Length==6&&uint.TryParse(t,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var rgb)){hex.BorderBrush=null;SetFromUser(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));return true;}
  hex.BorderBrush=Brushes.IndianRed;hex.ToolTip="Use six hex digits, for example B8C1C3.";return false;
 }
 void FromHsv(){SetFromUser(FromHsv(h,s,v));}
 void Show(){updating=true;try{swatch.Background=new SolidColorBrush(color);if(!hex.IsKeyboardFocusWithin){hex.Text=$"#{color.R:X2}{color.G:X2}{color.B:X2}";hex.BorderBrush=null;}square.InvalidateVisual();hue.InvalidateVisual();}finally{updating=false;}}
 static (double H,double S,double V) ToHsv(Color c){double r=c.R/255d,g=c.G/255d,b=c.B/255d;var mx=Math.Max(r,Math.Max(g,b));var mn=Math.Min(r,Math.Min(g,b));var d=mx-mn;double hh=0;if(d>1e-9)hh=mx==r?60*(((g-b)/d)%6):mx==g?60*((b-r)/d+2):60*((r-g)/d+4);if(hh<0)hh+=360;return(hh,mx<=0?0:d/mx,mx);}
 internal static Color FromHsv(double hh,double ss,double vv){var c=vv*ss;var x=c*(1-Math.Abs(hh/60%2-1));var m=vv-c;(double r,double g,double b)=hh<60?(c,x,0d):hh<120?(x,c,0d):hh<180?(0d,c,x):hh<240?(0d,x,c):hh<300?(x,0d,c):(c,0d,x);static byte B(double t)=>(byte)Math.Clamp(Math.Round(t*255),0,255);return Color.FromRgb(B(r+m),B(g+m),B(b+m));}
 sealed class HsvSquare(ColorField owner):FrameworkElement
 {
  protected override void OnRender(DrawingContext dc)
  {
   var w=ActualWidth;var hh=ActualHeight;var r=new Rect(0,0,w,hh);dc.DrawRectangle(new SolidColorBrush(FromHsv(owner.h,1,1)),null,r);
   dc.DrawRectangle(new LinearGradientBrush(Colors.White,Color.FromArgb(0,255,255,255),0),null,r);dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0,0,0,0),Colors.Black,90),null,r);
   var p=new Point(owner.s*w,(1-owner.v)*hh);dc.DrawEllipse(null,new Pen(Brushes.Black,3),p,5,5);dc.DrawEllipse(null,new Pen(Brushes.White,1.5),p,5,5);
  }
  void Pick(Point p){owner.s=Math.Clamp(p.X/Math.Max(1,ActualWidth),0,1);owner.v=Math.Clamp(1-p.Y/Math.Max(1,ActualHeight),0,1);owner.FromHsv();}
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){CaptureMouse();Pick(e.GetPosition(this));e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e){if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Pick(e.GetPosition(this));}
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){ReleaseMouseCapture();}
 }
 sealed class HueStrip(ColorField owner):FrameworkElement
 {
  protected override void OnRender(DrawingContext dc)
  {
   var w=ActualWidth;var hh=ActualHeight;var stops=new GradientStopCollection();for(var i=0;i<=6;i++)stops.Add(new GradientStop(FromHsv(i*60%360,1,1),i/6d));stops[^1]=new GradientStop(FromHsv(359.9,1,1),1);
   dc.DrawRoundedRectangle(new LinearGradientBrush(stops,0),null,new Rect(0,0,w,hh),3,3);var x=owner.h/360*w;dc.DrawRectangle(null,new Pen(Brushes.White,2),new Rect(x-2,-1,4,hh+2));
  }
  void Pick(Point p){owner.h=Math.Clamp(p.X/Math.Max(1,ActualWidth),0,.9999)*360;if(owner.s<.02)owner.s=.5;if(owner.v<.02)owner.v=.8;owner.FromHsv();}
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){CaptureMouse();Pick(e.GetPosition(this));e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e){if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Pick(e.GetPosition(this));}
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){ReleaseMouseCapture();}
 }
}

// Segmented single-choice bar (viewport shading, camera tabs style).
sealed class Segmented : StackPanel
{
 readonly List<ToggleButton> buttons=[];int selected=-1;
 public event Action<int>? SelectionChanged;
 public int Selected{get=>selected;set{if(value==selected)return;selected=value;for(var i=0;i<buttons.Count;i++)buttons[i].IsChecked=i==value;}}
 static readonly ControlTemplate Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Border x:Name="B" Background="#242424" BorderBrush="#111111" BorderThickness="0,0,1,0" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#333333"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="#1C4A82"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 public Segmented(string name){Name=name;Orientation=Orientation.Horizontal;}
 public ToggleButton Add(object content,string tip,string? name=null)
 {
  var index=buttons.Count;var b=new ToggleButton{Content=content,ToolTip=tip,Template=Template,Padding=new(9,3,9,3),Focusable=false,Foreground=Props.Text};if(name is not null)b.Name=name;
  b.Click+=(s,e)=>{b.IsChecked=index==selected;if(index!=selected){Selected=index;SelectionChanged?.Invoke(index);}};buttons.Add(b);Children.Add(new Border{Child=b,BorderBrush=TimelineInk.B(0xFF111111),BorderThickness=new(index==0?1:0,1,index==0?0:0,1),CornerRadius=new(0)});return b;
 }
 internal void ClickForChecks(int index){Selected=index;SelectionChanged?.Invoke(index);}
}
