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
 // Every row on every page: the label from the left edge, the control, and a narrow column for the key diamond. The key column stays empty
 // on rows that cannot be animated, so all controls share one width and every diamond stands in one line.
 internal const double LabelWidth=108,KeyColumn=22,RowHeight=24;
 internal static Brush Ink(string key,uint fallback)=>Application.Current?.TryFindResource(key) as Brush??TimelineInk.B(fallback);
 internal static Brush Text=>Ink("Text",0xFFD4D4D4);internal static Brush Muted=>Ink("Muted",0xFF8C8C8C);internal static Brush RowLabel=>Ink("RowLabel",0xFFB4B4B4);
 internal static TextBlock Label(string text,bool muted=false,double size=11.5)=>new(){Text=text,Foreground=muted?Muted:Text,FontSize=size,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
 internal static TextBlock Note(string text){var t=Label(text,true,10.5);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.Margin=new(LabelWidth,0,KeyColumn,4);return t;}
 // A collapsible category. The body is a plain StackPanel of rows. `summary` is the one-line readout shown while the section is
 // collapsed; `reset` puts the section's values back and its button appears only while `modified` says something differs. `toggle` is an
 // optional on/off switch in the header (the section's effect), clickable without opening or closing the section.
 // `key` is the header switch's key toggle (a keyed switch holds until its next key); it sits beside the title.
 internal static StackPanel Section(Panel parent,string title,bool open=true,string? name=null,Func<string>? summary=null,Action? reset=null,Func<bool>? modified=null,CheckBox? toggle=null,KeyToggle? key=null)
 {
  var body=new StackPanel{Margin=new(0,2,0,2)};var header=new SectionHeader(title,name,summary,reset,modified,toggle,key);var e=new Expander{Header=header,IsExpanded=open,Content=body,Margin=new(0,0,0,1)};if(name is not null)e.Name=name;header.Attach(e);parent.Children.Add(e);return body;
 }
 // A category that is always open: its few settings are the ones used on every shot, so there is nothing to unfold.
 internal static StackPanel OpenSection(Panel parent,string title,string name,Func<string>? summary=null,Action? reset=null,Func<bool>? modified=null)
 {
  var body=new StackPanel();var header=new SectionHeader(title,name,summary,reset,modified);var e=new OpenCategory{Header=header,Content=body,Name=name,Style=Application.Current?.TryFindResource("OpenCategory") as Style};header.Attach(e);parent.Children.Add(e);return body;
 }
 // Every section header under `root` re-reads its readout and reset state.
 internal static void RefreshHeaders(DependencyObject root){foreach(var h in Logical(root).OfType<Expander>().Select(e=>e.Header).OfType<SectionHeader>())h.Update();}
 internal static IEnumerable<DependencyObject> Logical(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Logical(child))yield return nested;}
 // The label a row, toggle or command is found by in the Properties search.
 internal static readonly DependencyProperty SearchLabelProperty=DependencyProperty.RegisterAttached("SearchLabel",typeof(string),typeof(Props),new PropertyMetadata(null));
 internal static string? SearchLabel(DependencyObject d)=>(string?)d.GetValue(SearchLabelProperty);
 static Grid Columns(double keys){var grid=new Grid{Margin=new(0,2,0,2),MinHeight=RowHeight};grid.ColumnDefinitions.Add(new(){Width=new GridLength(LabelWidth)});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new GridLength(keys)});return grid;}
 // The same row in a dialog, where nothing is animated.
 internal static Grid DialogRow(Panel parent,string label,UIElement control,string? tip=null)=>Row(parent,label,control,tip,0);
 internal static Grid Row(Panel parent,string label,UIElement control,string? tip=null,double keys=KeyColumn)
 {
  var grid=Columns(keys);grid.SetValue(SearchLabelProperty,label);if(control is TextBox or Button or Segmented&&control is FrameworkElement{} fill){fill.Margin=new(0);fill.HorizontalAlignment=HorizontalAlignment.Stretch;}
  var text=Label(label);text.Foreground=RowLabel;text.Margin=new(0,0,6,0);if(tip is not null){text.ToolTip=tip;if(control is FrameworkElement fe&&fe.ToolTip is null)fe.ToolTip=tip;}
  grid.Children.Add(text);Grid.SetColumn(control,1);grid.Children.Add(control);parent.Children.Add(grid);if(control is FrameworkElement f)AutomationProperties.SetName(f,label);
  void Dim()=>text.Opacity=control.IsEnabled?1:.45;control.IsEnabledChanged+=(s,e)=>Dim();Dim();return grid;
 }
 // Lets a row's control use the key column too, for the preset lists at the top of a page.
 internal static Grid Wide(Grid row){Grid.SetColumnSpan(row.Children[1],2);return row;}
 // A row whose value can be animated. key is null for a property that cannot be keyed.
 internal static Grid KeyRow(Panel parent,string label,UIElement control,KeyToggle? key,string? tip=null)
 {
  var grid=Row(parent,label,control,tip);AddKey(grid,key,label);return grid;
 }
 static void AddKey(Grid row,KeyToggle? key,string label){if(key is null)return;Grid.SetColumn(key,2);row.Children.Add(key);AutomationProperties.SetName(key,"Animate "+label);}
 // On/off is always the same switch: its name on the left, the switch at the right end of the control column.
 internal static CheckBox AsSwitch(CheckBox box)
 {
  if(Application.Current?.TryFindResource("Switch") is Style style)box.Style=style;box.Focusable=false;box.Margin=new(0,2,KeyColumn,2);box.HorizontalAlignment=HorizontalAlignment.Stretch;return box;
 }
 // A switch without its name, for a section header or beside a value.
 internal static CheckBox AsBareSwitch(CheckBox box){AsSwitch(box);box.Content=null;box.Padding=new(0);box.Margin=new(0);box.HorizontalAlignment=HorizontalAlignment.Left;box.VerticalAlignment=VerticalAlignment.Center;return box;}
 // On/off and strength in one row (effects, sounds).
 internal static Grid SwitchField(Panel parent,string label,CheckBox box,KeyToggle? boxKey,ValueField field,KeyToggle? fieldKey,string? tip=null)
 {
  var inner=new Grid();inner.ColumnDefinitions.Add(new(){Width=GridLength.Auto});inner.ColumnDefinitions.Add(new(){Width=new GridLength(boxKey is null?8:KeyColumn)});inner.ColumnDefinitions.Add(new());inner.Children.Add(AsBareSwitch(box));
  if(boxKey is not null){Grid.SetColumn(boxKey,1);inner.Children.Add(boxKey);AutomationProperties.SetName(boxKey,"Animate "+label+" on");}Grid.SetColumn(field,2);inner.Children.Add(field);
  var row=KeyRow(parent,label,inner,fieldKey,tip);AutomationProperties.SetName(box,label+" on");AutomationProperties.SetName(field,label+" strength");return row;
 }
 // A heading inside a section, with its own reset at the right when it has one.
 internal static Grid Group(Panel parent,string title,Button? reset=null)
 {
  var grid=Columns(KeyColumn);grid.Margin=new(0,8,0,0);var text=Label(title);text.FontWeight=FontWeights.SemiBold;Grid.SetColumnSpan(text,2);grid.Children.Add(text);if(reset is not null){Grid.SetColumn(reset,2);grid.Children.Add(reset);}parent.Children.Add(grid);return grid;
 }
 // The small "put it back" arrow that every section and group uses.
 internal static Button ResetIcon(string name,string what,Action action)
 {
  var b=new Button{Name=name,Content=new TextBlock{Text="\uE7A7",FontFamily=new("Segoe MDL2 Assets"),FontSize=11,Foreground=Muted},ToolTip="Reset "+what,Width=KeyColumn,Height=20,MinHeight=0};b.Style=Application.Current?.TryFindResource("Tool") as Style;
  b.Focusable=false;b.Padding=new(0);b.Margin=new(0);b.MinHeight=0;b.Cursor=Cursors.Hand;b.Click+=(s,e)=>{action();e.Handled=true;};AutomationProperties.SetName(b,"Reset "+what);return b;
 }
 // The last line of a page: everything on it back to how it started.
 internal static Button PageReset(Panel page,string label,string name,Action action,string tip)
 {
  var b=Command(label,name,action,tip);b.Style=Application.Current?.TryFindResource("Tool") as Style;b.Foreground=RowLabel;b.Padding=new(10,3,10,3);b.Margin=new(12,10,12,14);b.HorizontalAlignment=HorizontalAlignment.Center;page.Children.Add(b);return b;
 }
 // A switch row with a key column, for a switch that can be keyed (the key toggle is made from the box, as SceneKeyRows.Add needs it).
 internal static CheckBox ToggleKey(Panel parent,string label,string name,Func<CheckBox,KeyToggle?> key,Action<bool> changed,string? tip=null)
 {
  var box=AsSwitch(new CheckBox{Name=name,Content=label,ToolTip=tip});box.Margin=new(0);box.SetValue(SearchLabelProperty,label);box.Checked+=(s,e)=>changed(true);box.Unchecked+=(s,e)=>changed(false);
  var grid=Columns(KeyColumn);Grid.SetColumnSpan(box,2);grid.Children.Add(box);AddKey(grid,key(box),label);parent.Children.Add(grid);return box;
 }
 internal static CheckBox Toggle(Panel parent,string label,string name,Action<bool> changed,string? tip=null)
 {
  var box=AsSwitch(new CheckBox{Name=name,Content=label,ToolTip=tip});box.SetValue(SearchLabelProperty,label);box.Checked+=(s,e)=>changed(true);box.Unchecked+=(s,e)=>changed(false);parent.Children.Add(box);return box;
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
 // A row of equal buttons in the control column; they wrap when their names need more room.
 internal static Grid Buttons(Panel parent,params Button[] buttons)=>Buttons(parent,"",buttons);
 internal static Grid Buttons(Panel parent,string label,params Button[] buttons){var row=Row(parent,label,new ButtonStrip(buttons));row.ClearValue(SearchLabelProperty);return row;}
 // Three number boxes side by side (position, rotation).
 internal static Grid Triple(Panel parent,string label,TextBox[] boxes,string? tip=null)
 {var g=new UniformGrid{Rows=1,Margin=new(0,0,-4,0)};foreach(var b in boxes){b.MinWidth=0;b.Margin=new(0,0,4,0);b.Padding=new(3,1,3,1);b.FontSize=11.5;b.TextAlignment=TextAlignment.Center;g.Children.Add(b);}return Row(parent,label,g,tip);}
 // Longer explanations sit on the section's title, out of the way of its values.
 internal static void Tip(StackPanel body,string text){if(body.Parent is Expander{Header:FrameworkElement header})header.ToolTip=text;}
 internal static ComboBox Choice(string name,string[] items,Action<int> changed){var c=new ComboBox{Name=name,ItemsSource=items,Focusable=false};c.SelectionChanged+=(s,e)=>{if(c.SelectedIndex>=0)changed(c.SelectedIndex);};return c;}
 internal static string Number(double v,int decimals)=>v.ToString("F"+decimals,CultureInfo.InvariantCulture);
}

// Equal buttons side by side. When a name would not fit, they stand in fewer columns; the last line always fills the width.
sealed class ButtonStrip:Panel
{
 const double Gap=4;
 public ButtonStrip(IEnumerable<Button> buttons){foreach(var b in buttons){b.Margin=new(0);b.Padding=new(5,2,5,2);b.FontSize=11.5;b.MinHeight=Props.RowHeight;Children.Add(b);}}
 int Fit(double width){var n=Children.Count;if(n==0)return 1;var widest=Children.Cast<UIElement>().Max(c=>c.DesiredSize.Width);var columns=double.IsFinite(width)?Math.Clamp((int)Math.Floor((width+Gap+.5)/(widest+Gap)),1,n):n;return n==4&&columns==3?2:columns;}
 protected override Size MeasureOverride(Size available)
 {
  foreach(UIElement c in Children)c.Measure(new(double.PositiveInfinity,double.PositiveInfinity));if(Children.Count==0)return new();var columns=Fit(available.Width);var rows=(Children.Count+columns-1)/columns;var height=Children.Cast<UIElement>().Max(c=>c.DesiredSize.Height);
  return new(double.IsFinite(available.Width)?available.Width:Children.Cast<UIElement>().Max(c=>c.DesiredSize.Width)*columns+Gap*(columns-1),rows*height+(rows-1)*Gap);
 }
 protected override Size ArrangeOverride(Size size)
 {
  if(Children.Count==0)return size;var columns=Fit(size.Width);var height=Children.Cast<UIElement>().Max(c=>c.DesiredSize.Height);
  for(var i=0;i<Children.Count;i++){var row=i/columns;var inRow=Math.Min(columns,Children.Count-row*columns);var w=(size.Width-Gap*(inRow-1))/inRow;Children[i].Arrange(new Rect(i%columns*(w+Gap),row*(height+Gap),Math.Max(0,w),height));}return size;
 }
}

// Section header: title, a muted one-line readout while collapsed, a reset while the section differs from its defaults, its on/off switch
// and, in the same line as every row's diamond, the switch's key.
// ToString() is the title, so code that reads Expander.Header as text keeps working.
sealed class OpenCategory : Expander
{
 static OpenCategory()=>IsExpandedProperty.OverrideMetadata(typeof(OpenCategory),new FrameworkPropertyMetadata(true,FrameworkPropertyMetadataOptions.None,null,(d,v)=>true));
}
// The first line of a page: a colour bar, what is selected and one line about it.
sealed class SelectionTitle : Border
{
 readonly TextBlock title=new(){FontSize=13,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis},line=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};readonly Border bar=new(){Width=4,CornerRadius=new(1.5),Margin=new(0,1,9,1)};
 internal string Title=>title.Text;internal string Line=>line.Text;
 internal SelectionTitle(string name)
 {
  Name=name;Padding=new(12,9,12,9);BorderBrush=TimelineInk.B(0xFF111111);BorderThickness=new(0,0,0,1);title.Foreground=TimelineInk.B(0xFFE6E6E6);line.Foreground=Props.Muted;
  var dock=new DockPanel();DockPanel.SetDock(bar,Dock.Left);dock.Children.Add(bar);dock.Children.Add(new StackPanel{Children={title,line}});Child=dock;
 }
 internal void Show(string text,string detail,uint argb){if(title.Text!=text)title.Text=text;if(line.Text!=detail)line.Text=detail;bar.Background=TimelineInk.B(argb);}
}
sealed class SectionHeader : Grid
{
 readonly Func<string>? summary;readonly Func<bool>? modified;readonly TextBlock readout;readonly Button? reset;Expander? owner;
 public string Title {get;}
 internal string Readout=>readout.Visibility==Visibility.Visible?readout.Text:"";
 internal Button? ResetButton=>reset;internal CheckBox? Toggle {get;}
 public SectionHeader(string title,string? name,Func<string>? summary,Action? reset,Func<bool>? modified,CheckBox? toggle=null,KeyToggle? key=null)
 {
  Title=title;this.summary=summary;this.modified=modified;Background=Brushes.Transparent;MinHeight=20;ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new());ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var heading=new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center};
  Children.Add(heading);var tools=new StackPanel{Orientation=Orientation.Horizontal};SetColumn(tools,2);Children.Add(tools);
  readout=new TextBlock{FontWeight=FontWeights.Normal,FontSize=11,Foreground=Props.Muted,Margin=new(10,0,6,0),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed};
  if(name is not null)readout.Name=name+"Readout";SetColumn(readout,1);Children.Add(readout);
  if(reset is not null){this.reset=Props.ResetIcon(name is null?"":name+"Reset",title,()=>{reset();Update();});this.reset.Visibility=Visibility.Collapsed;tools.Children.Add(this.reset);}
  if(toggle is not null)
  {
   Toggle=Props.AsBareSwitch(toggle);toggle.Margin=new(4,0,key is null?Props.KeyColumn:0,0);AutomationProperties.SetName(toggle,title+" on");tools.Children.Add(toggle);if(key is not null){key.Height=20;AutomationProperties.SetName(key,"Animate "+title+" on");tools.Children.Add(key);}
  }
 }
 internal void Attach(Expander e){owner=e;e.Expanded+=(s,a)=>{if(a.OriginalSource==e)Update();};e.Collapsed+=(s,a)=>{if(a.OriginalSource==e)Update();};Update();}
 internal void Update()
 {
  var collapsed=owner is {IsExpanded:false} or OpenCategory;var text=collapsed&&summary is not null?summary():"";if(readout.Text!=text)readout.Text=text;readout.Visibility=text.Length>0?Visibility.Visible:Visibility.Collapsed;
  if(reset is not null)reset.Visibility=modified?.Invoke()==true?Visibility.Visible:Visibility.Collapsed;
 }
 public override string ToString()=>Title;
}

// A numeric field shown as a filled bar: drag left/right to change it (Shift = fine, Ctrl = snap to whole steps), click to type.
// Typed text is a draft until Enter or focus leaves; an out-of-range entry stays highlighted and is never applied.
// The drag in progress (a value bar, the sun map, the colour picker, a timeline key) and how to cancel it. Right-click or Esc during a
// drag cancels it (Blender, After Effects); a cancelled drag leaves no value, key, undo step or unsaved change behind.
static class DragCancel
{
 static object? owner;static Func<bool>? cancel;
 internal static void Begin(object who,Func<bool> how){owner=who;cancel=how;}
 internal static void End(object who){if(ReferenceEquals(owner,who)){owner=null;cancel=null;}}
 internal static bool Active=>owner is not null;
 internal static bool CancelActive(){var how=cancel;owner=null;cancel=null;return how is not null&&how();}
}
sealed class ValueField : Grid
{
 readonly Bar bar;readonly TextBox box=new(){Visibility=Visibility.Collapsed,TextAlignment=TextAlignment.Center,Padding=new(2,0,2,0),Margin=new(0),MinHeight=Props.RowHeight,FontSize=11.5};
 readonly double min,max,step;readonly int decimals;readonly string unit;double value;bool editing;KeyMark keyState;
 public event Action<double>? ValueChanged;
 // A drag was cancelled (right-click or Esc): the bar shows its value from before the drag again; the token is the drag's DragGesture.
 public event Action<object>? DragCancelled;
 // Simulates a drag through these values, then releases it or cancels it.
 internal void DragForChecks(IEnumerable<double> values,bool cancel){bar.BeginForChecks();foreach(var v in values)Apply(v);if(cancel)bar.Cancel();else bar.EndForChecks();}
 internal void ScrubForChecks(IEnumerable<double> pixels,double width,bool fine=false,bool whole=false,bool cancel=false){var start=value;bar.BeginForChecks();foreach(var x in pixels)Scrub(start,x,width,fine,whole);if(cancel)bar.Cancel();else bar.EndForChecks();}
 internal bool DragActiveForChecks(IEnumerable<double> values){bar.BeginForChecks();foreach(var v in values)Apply(v);return DragCancel.Active;}
 // Animation state shown on the bar (Blender's convention): amber on a key, green while interpolated between keys.
 public KeyMark KeyState{get=>keyState;set{if(keyState==value)return;keyState=value;bar.InvalidateVisual();}}
 public double Value=>value;public bool IsEditing=>editing;
 double? dragUnitsPerPixel;bool Slides=>step<=0||(max-min)/step<=2000;
 // Optional scrub rate in displayed units; typing and saved values retain the field's complete range.
 public double? DragUnitsPerPixel{get=>dragUnitsPerPixel;set{if(value is { } rate&&(!double.IsFinite(rate)||rate<=0))throw new ArgumentOutOfRangeException(nameof(value));dragUnitsPerPixel=value;}}
 // A drag's token (one per mouse press) while the bar is being dragged; null for typed values. Scene keys merge one drag into one undo step.
 public object? DragGesture=>bar.Dragging?(object)(Name,bar.Presses):null;public double Minimum=>min;public double Maximum=>max;
 public string? Error {get;private set;}
 public ValueField(string name,double min,double max,double step,int decimals,string unit="")
 {
  Name=name;this.min=min;this.max=max;this.step=step;this.decimals=decimals;this.unit=unit;Height=Props.RowHeight;
  bar=new Bar(this);Children.Add(bar);Children.Add(box);box.Name=name+"Value";
  box.PreviewTextInput+=(s,e)=>e.Handled=!CanInsertNumber(e.Text);
  DataObject.AddPastingHandler(box,(s,e)=>{var text=e.DataObject.GetData(DataFormats.UnicodeText) as string??e.DataObject.GetData(DataFormats.Text) as string;if(text is null||!CanInsertNumber(text))e.CancelCommand();});
  box.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitText();e.Handled=true;}else if(e.Key==Key.Escape){Cancel();e.Handled=true;}};box.LostKeyboardFocus+=(s,e)=>{if(editing&&!CommitText())Cancel();};
  AutomationProperties.SetName(this,name);IsEnabledChanged+=(s,e)=>bar.InvalidateVisual();
 }
 // A unit ending in "/" is a prefix (f/2.8); every other unit follows the number.
 public string Display=>unit.EndsWith('/')?unit+Props.Number(value,decimals):Props.Number(value,decimals)+(unit.Length>0?" "+unit:"");
 // Model -> view, without raising ValueChanged.
 public void SetValue(double v){if(!double.IsFinite(v))return;var c=Math.Clamp(v,min,max);if(c==value&&!editing)return;value=c;bar.InvalidateVisual();}
 void Apply(double v,bool snap=true){v=Math.Clamp(v,min,max);if(snap&&step>0)v=Math.Round(Math.Round(v/step)*step,Math.Max(decimals,6));v=Math.Clamp(v,min,max);if(v==value)return;value=v;bar.InvalidateVisual();ValueChanged?.Invoke(v);}
 void Scrub(double start,double pixels,double width,bool fine,bool whole)
 {var delta=DragUnitsPerPixel is { } rate?pixels*rate:pixels/Math.Max(40,width)*(max-min);var next=start+delta*(fine?.1:1);if(whole&&step>0)next=Math.Round(next/(step*10))*step*10;Apply(next);}
 public void BeginEdit(){if(editing)return;editing=true;Error=null;box.BorderBrush=null;box.Text=Props.Number(value,Math.Max(decimals,1));box.Visibility=Visibility.Visible;bar.Visibility=Visibility.Hidden;box.Focus();box.SelectAll();}
 bool CanInsertNumber(string text)=>NumericDraft(box.Text.Remove(box.SelectionStart,box.SelectionLength).Insert(box.SelectionStart,text));
 // Permit incomplete signs, decimals and exponents while typing; completed numbers must be finite and invariant.
 static bool NumericDraft(string text)
 {
  static bool Digit(char c)=>c>='0'&&c<='9';
  static bool Finite(string s)=>double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)&&double.IsFinite(v);
  var i=0;var digits=0;if(i<text.Length&&(text[i]=='+'||text[i]=='-'))i++;
  while(i<text.Length&&Digit(text[i])){i++;digits++;}if(i<text.Length&&text[i]=='.'){i++;while(i<text.Length&&Digit(text[i])){i++;digits++;}}
  if(i==text.Length)return digits==0||Finite(text);if(digits==0||(text[i]!='e'&&text[i]!='E'))return false;i++;
  if(i<text.Length&&(text[i]=='+'||text[i]=='-'))i++;var exponent=i;while(i<text.Length&&Digit(text[i]))i++;
  return i==text.Length&&(i==exponent||Finite(text));
 }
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
 void End(){var restore=box.IsKeyboardFocusWithin;editing=false;bar.Visibility=Visibility.Visible;if(restore)bar.Focus();box.Visibility=Visibility.Collapsed;}
 sealed class Bar:FrameworkElement
 {
  readonly ValueField owner;Point down;double downValue;bool dragging,pressed;
  public bool Dragging=>dragging;public int Presses {get;private set;}
  public Bar(ValueField owner){this.owner=owner;Cursor=Cursors.SizeWE;Focusable=true;KeyboardNavigation.SetIsTabStop(this,false);}
  protected override void OnRender(DrawingContext dc)
  {
   // Disabled (e.g. Compensation while auto exposure is off): flat, grey fill and dim text, so it reads as unavailable. Animated (Blender's
   // convention): amber on a key, green while interpolated between keys.
   var w=ActualWidth;var h=ActualHeight;var on=owner.IsEnabled;var hover=on&&(IsMouseOver||dragging);
   var (back,edge,fill)=!on?(0xFF181818u,0xFF262626u,0xFF303438u):owner.keyState switch{KeyMark.OnKey=>(0xFF2A2310u,0xFF8C6A1Eu,hover?0xFF7A5E1Bu:0xFF6A5118u),KeyMark.Between=>(0xFF132219u,0xFF2F6A40u,hover?0xFF33663Fu:0xFF2B5736u),_=>(hover?0xFF1A1A1Au:0xFF141414u,hover?0xFF505050u:0xFF333333u,hover?0xFF2F659Fu:0xFF28568Au)};
   dc.DrawRoundedRectangle(TimelineInk.B(back),TimelineInk.P(edge,1),new Rect(.5,.5,Math.Max(0,w-1),Math.Max(0,h-1)),4,4);
   var text=new FormattedText(owner.Display,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,TimelineInk.Ui,11.5,TimelineInk.B(on?0xFFE6E6E6u:0xFF6E6E6Eu),VisualTreeHelper.GetDpi(this).PixelsPerDip);var textX=Math.Round((w-text.Width)/2);
   var t=owner.max>owner.min?(owner.value-owner.min)/(owner.max-owner.min):0;var zero=owner.min<0&&owner.max>0?-owner.min/(owner.max-owner.min):0;
   // A slider shows how far along its range it is and a grip at that place. A plain number (a position, a seed) has no useful range: arrows instead.
   if(owner.Slides)
   {
    var a=Math.Min(t,zero)*w;var b=Math.Max(t,zero)*w;dc.PushClip(new RectangleGeometry(new Rect(1,1,Math.Max(0,w-2),Math.Max(0,h-2)),3,3));if(b-a>.5)dc.DrawRectangle(TimelineInk.B(fill),null,new Rect(a,1,b-a,h-2));
    if(on)
    {
     // Behind the number the grip is only a notch at the top and bottom, so the number stays readable.
     var grip=TimelineInk.B(owner.keyState switch{KeyMark.OnKey=>0xFFF0A330u,KeyMark.Between=>0xFF5FC27Au,_=>hover?0xFFB9D7FAu:0xFF6FA8E8u});var x=Math.Clamp(t*w-1.5,1,Math.Max(1,w-4));
     if(x+3<textX-2||x>textX+text.Width+2)dc.DrawRectangle(grip,null,new Rect(x,1,3,h-2));else{dc.DrawRectangle(grip,null,new Rect(x,1,3,4));dc.DrawRectangle(grip,null,new Rect(x,h-5,3,4));}
    }
    dc.Pop();
   }
   else if(hover){var arrow=TimelineInk.P(0xFF8C8C8Cu,1.2);foreach(var (x,d) in new[]{(8d,-3d),(w-8,3d)}){dc.DrawLine(arrow,new(x-d/2,h/2-3),new(x+d/2,h/2));dc.DrawLine(arrow,new(x+d/2,h/2),new(x-d/2,h/2+3));}}
   dc.DrawText(text,new Point(textX,Math.Round((h-text.Height)/2)));
  }
  protected override void OnMouseEnter(MouseEventArgs e){base.OnMouseEnter(e);InvalidateVisual();}
  protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);InvalidateVisual();}
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);down=e.GetPosition(this);downValue=owner.value;pressed=true;Presses++;dragging=false;CaptureMouse();e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e)
  {
   base.OnMouseMove(e);if(!pressed||e.LeftButton!=MouseButtonState.Pressed)return;var p=e.GetPosition(this);var dx=p.X-down.X;if(!dragging&&Math.Abs(dx)<3&&Math.Abs(p.Y-down.Y)<3)return;if(!dragging){dragging=true;DragCancel.Begin(this,Cancel);}
   owner.Scrub(downValue,dx,ActualWidth,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
  }
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);if(!pressed)return;var p=e.GetPosition(this);var wasDragging=dragging||Math.Abs(p.X-down.X)>=3||Math.Abs(p.Y-down.Y)>=3;pressed=false;DragCancel.End(this);ReleaseMouseCapture();if(!wasDragging)owner.BeginEdit();dragging=false;InvalidateVisual();e.Handled=true;}
  protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){base.OnMouseRightButtonDown(e);if(pressed){Cancel();e.Handled=true;}}
  protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);pressed=false;dragging=false;DragCancel.End(this);InvalidateVisual();}
  // Right-click or Esc while the button is held: back to the value from before the press, and the owner undoes what the drag did.
  internal bool Cancel()
  {
   if(!pressed)return false;var token=owner.DragGesture;var moved=dragging;pressed=false;dragging=false;DragCancel.End(this);if(IsMouseCaptured)ReleaseMouseCapture();
   // An owner that handles cancels restores its model exactly; any other owner (the Render dialog's sampling fields) gets the value
   // from before the press back as an ordinary edit, so the field and its model never disagree.
   if(moved){if(owner.DragCancelled is { } cancelled&&token is not null){owner.value=downValue;InvalidateVisual();cancelled(token);}else owner.Apply(downValue,false);}return true;
  }
  internal void BeginForChecks(){downValue=owner.value;pressed=true;Presses++;dragging=true;DragCancel.Begin(this,Cancel);}
  internal void EndForChecks(){pressed=false;dragging=false;DragCancel.End(this);}
 }
}

// Colour field: swatch + hex. Clicking opens a picker with a saturation/value square, a hue strip, hex entry and a few presets.
sealed class ColorField : Grid
{
 readonly Border swatch=new(){Width=34,Height=20,CornerRadius=new(4),BorderThickness=new(1),BorderBrush=TimelineInk.B(0xFF2E2E2E),Margin=new(0,0,6,0)};
 readonly TextBox hex=new(){Margin=new(0),Padding=new(5,0,5,0),FontSize=11.5,MinHeight=Props.RowHeight};readonly Popup popup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom};
 readonly HsvSquare square;readonly HueStrip hue;double h,s,v;Color color;bool updating;KeyMark keyState;
 public event Action<Color>? ColorChanged;
 // A picker drag was cancelled (right-click or Esc); the token is the drag's Gesture.
 public event Action<object>? DragCancelled;
 public KeyMark KeyState{get=>keyState;set{if(keyState==value)return;keyState=value;if(value is KeyMark.OnKey or KeyMark.Between)hex.Background=TimelineInk.B(value==KeyMark.OnKey?0xFF2A2310u:0xFF132219u);else hex.ClearValue(Control.BackgroundProperty);}}
 public Color Value=>color;
 int picks;UIElement? picking;
 // While the picker's square or hue strip is dragged, one token per press (one undo step for scene keys).
 internal object? Gesture=>picking is not null?(object)(Name,picks):null;
 public ColorField(string name,(string Name,Color Color)[] presets)
 {
  Name=name;Focusable=true;KeyboardNavigation.SetIsTabStop(this,false);ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new());Height=Props.RowHeight;
  var button=new Button{Content=swatch,Padding=new(0),Margin=new(0),Focusable=false,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,MinHeight=20,ToolTip="Open the colour picker"};Children.Add(button);
  hex.Name=name+"Hex";Grid.SetColumn(hex,1);Children.Add(hex);hex.KeyDown+=(o,e)=>{if(e.Key==Key.Enter){if(CommitHex())EndHexEdit();e.Handled=true;}else if(e.Key==Key.Escape){hex.Text=$"#{color.R:X2}{color.G:X2}{color.B:X2}";EndHexEdit();e.Handled=true;}};hex.LostKeyboardFocus+=(o,e)=>CommitHex();
  square=new HsvSquare(this){Width=200,Height=140};hue=new HueStrip(this){Width=200,Height=14,Margin=new(0,8,0,8)};
  var presetRow=new WrapPanel{Width=200};foreach(var p in presets){var c=p.Color;var b=new Button{Width=30,Height=20,Padding=new(0),Margin=new(0,0,4,4),Focusable=false,ToolTip=p.Name,Background=new SolidColorBrush(c),BorderBrush=TimelineInk.B(0xFF111111),Content=null};b.Click+=(o,e)=>SetFromUser(c);presetRow.Children.Add(b);}
  popup.Child=new Border{Background=TimelineInk.B(0xFF202020),BorderBrush=TimelineInk.B(0xFF3A3A3A),BorderThickness=new(1),CornerRadius=new(4),Padding=new(10),Child=new StackPanel{Children={square,hue,presetRow}}};popup.PlacementTarget=this;
  button.Click+=(o,e)=>popup.IsOpen=!popup.IsOpen;
 }
 public void SetValue(Color c){if(c==color)return;color=c;(h,s,v)=ToHsv(c);Show();}
 internal void SetFromUser(Color c){if(c==color)return;color=c;(h,s,v)=ToHsv(c);Show();ColorChanged?.Invoke(c);}
 internal bool TypeForChecks(string text){hex.Text=text;return CommitHex();}
 void EndHexEdit(){if(hex.IsKeyboardFocusWithin)Focus();Show();}
 bool CommitHex()
 {
  if(updating)return true;var t=hex.Text.Trim().TrimStart('#');
  if(t.Length==6&&uint.TryParse(t,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var rgb)){hex.BorderBrush=null;SetFromUser(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));return true;}
  hex.BorderBrush=Brushes.IndianRed;hex.ToolTip="Use six hex digits, for example B8C1C3.";return false;
 }
 void FromHsv(){SetFromUser(FromHsv(h,s,v));}
 void BeginPick(UIElement part){picks++;picking=part;DragCancel.Begin(part,()=>CancelPick(part));}
 void EndPick(UIElement part){if(picking==part)picking=null;DragCancel.End(part);}
 bool CancelPick(UIElement part)
 {
  if(picking!=part)return false;var token=Gesture;EndPick(part);if(part.IsMouseCaptured)part.ReleaseMouseCapture();if(token is not null)DragCancelled?.Invoke(token);return true;
 }
 // Simulates a picker drag over these colours, then releases it or cancels it.
 internal void PickForChecks(IEnumerable<Color> colours,bool cancel){BeginPick(square);foreach(var c in colours)SetFromUser(c);if(cancel)CancelPick(square);else EndPick(square);}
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
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){CaptureMouse();owner.BeginPick(this);Pick(e.GetPosition(this));e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e){if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Pick(e.GetPosition(this));}
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){ReleaseMouseCapture();owner.EndPick(this);}
  protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){if(owner.CancelPick(this))e.Handled=true;}
  protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);owner.EndPick(this);}
 }
 sealed class HueStrip(ColorField owner):FrameworkElement
 {
  protected override void OnRender(DrawingContext dc)
  {
   var w=ActualWidth;var hh=ActualHeight;var stops=new GradientStopCollection();for(var i=0;i<=6;i++)stops.Add(new GradientStop(FromHsv(i*60%360,1,1),i/6d));stops[^1]=new GradientStop(FromHsv(359.9,1,1),1);
   dc.DrawRoundedRectangle(new LinearGradientBrush(stops,0),null,new Rect(0,0,w,hh),3,3);var x=owner.h/360*w;dc.DrawRectangle(null,new Pen(Brushes.White,2),new Rect(x-2,-1,4,hh+2));
  }
  void Pick(Point p){owner.h=Math.Clamp(p.X/Math.Max(1,ActualWidth),0,.9999)*360;if(owner.s<.02)owner.s=.5;if(owner.v<.02)owner.v=.8;owner.FromHsv();}
  protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){CaptureMouse();owner.BeginPick(this);Pick(e.GetPosition(this));e.Handled=true;}
  protected override void OnMouseMove(MouseEventArgs e){if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Pick(e.GetPosition(this));}
  protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){ReleaseMouseCapture();owner.EndPick(this);}
  protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){if(owner.CancelPick(this))e.Handled=true;}
  protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);owner.EndPick(this);}
 }
}

// The key toggle at the right of an animatable row (UE Details key button / Blender keyframe dot). Hollow grey: not animated (click
// animates it with a key at the playhead). Filled amber: a key at the playhead (click deletes it). Amber outline: animated between keys
// (click adds a key). Dim outline: outside the keyed span, holding the nearest key's value. A single key holds at every moment.
enum KeyMark{None,OnKey,Between,Outside}
sealed class KeyToggle : FrameworkElement
{
 KeyMark mark;bool gated;
 public KeyMark Mark{get=>mark;set{if(mark==value)return;mark=value;InvalidateVisual();}}
 // The property's switch (custom sun, fog, depth of field) is off: keys are kept but have no effect.
 public bool Gated{get=>gated;set{if(gated==value)return;gated=value;InvalidateVisual();}}
 public event Action? Toggled;public event Action? MenuRequested;
 public KeyToggle(string name){Name=name;Width=Props.KeyColumn;Height=22;Cursor=Cursors.Hand;Focusable=false;IsEnabledChanged+=(s,e)=>InvalidateVisual();}
 internal void ClickForChecks()=>Toggled?.Invoke();
 protected override void OnMouseEnter(MouseEventArgs e){base.OnMouseEnter(e);InvalidateVisual();}
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);InvalidateVisual();}
 // The press is taken here so a key toggle in a section header does not also open or close the section.
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);e.Handled=true;}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);Toggled?.Invoke();e.Handled=true;}
 protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){base.OnMouseRightButtonUp(e);MenuRequested?.Invoke();e.Handled=true;}
 protected override void OnRender(DrawingContext dc)
 {
  var w=ActualWidth;var h=ActualHeight;dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));if(!IsEnabled)dc.PushOpacity(.3);
  var cx=Math.Round(w/2)+.5;var cy=Math.Round(h/2)+.5;var r=IsMouseOver?6:5.5;var shape=TimelineInk.Poly(new(cx,cy-r),new(cx+r,cy),new(cx,cy+r),new(cx-r,cy));
  const uint amber=0xFFF0A330;
  switch(mark)
  {
   case KeyMark.OnKey:dc.DrawGeometry(TimelineInk.B(gated?0xFF8A7650u:amber),TimelineInk.P(0xFF101010,1),shape);break;
   case KeyMark.Between:dc.DrawGeometry(TimelineInk.B(0xFF1C1C1C),TimelineInk.P(gated?0xFF8A7650u:amber,1.6),shape);break;
   case KeyMark.Outside:dc.DrawGeometry(null,TimelineInk.P(TimelineInk.Alpha(amber,0x80),1.3),shape);break;
   default:dc.DrawGeometry(null,TimelineInk.P(IsMouseOver?0xFFB0B0B0u:0xFF5E5E5Eu,1.2),shape);break;
  }
  if(!IsEnabled)dc.Pop();
 }
}

// A choice between a few options, all of them visible. The options share the width, each as wide as its name needs.
sealed class Segmented : Panel
{
 const double Inset=2;
 (double Total,double Height) Natural(){double w=0,h=0;foreach(UIElement c in Children){c.Measure(new(double.PositiveInfinity,double.PositiveInfinity));w+=c.DesiredSize.Width;h=Math.Max(h,c.DesiredSize.Height);}return(w,h);}
 protected override Size MeasureOverride(Size available){var (w,h)=Natural();w+=Inset*2;return new(double.IsFinite(available.Width)?Math.Min(w,available.Width):w,Math.Max(Props.RowHeight,h+Inset*2));}
 protected override Size ArrangeOverride(Size size)
 {
  var total=Children.Cast<UIElement>().Sum(c=>c.DesiredSize.Width);var room=Math.Max(0,size.Width-Inset*2);var x=Inset;foreach(UIElement c in Children){var w=total<=0?0:room>=total?c.DesiredSize.Width+(room-total)/Children.Count:room*c.DesiredSize.Width/total;c.Arrange(new Rect(x,Inset,w,Math.Max(0,size.Height-Inset*2)));x+=w;}return size;
 }
 protected override void OnRender(DrawingContext dc)=>dc.DrawRoundedRectangle(TimelineInk.B(0xFF141414),TimelineInk.P(0xFF333333,1),new Rect(.5,.5,Math.Max(0,ActualWidth-1),Math.Max(0,ActualHeight-1)),4,4);
 readonly List<ToggleButton> buttons=[];int selected=-1;
 public event Action<int>? SelectionChanged;
 public int Selected{get=>selected;set{if(value==selected)return;selected=value;for(var i=0;i<buttons.Count;i++)buttons[i].IsChecked=i==value;}}
 static readonly ControlTemplate Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Border x:Name="B" Background="Transparent" CornerRadius="3" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#2A2A2A"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="#28568A"/></Trigger>
   <Trigger Property="IsEnabled" Value="False"><Setter TargetName="B" Property="Opacity" Value="0.45"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 public Segmented(string name){Name=name;}
 public ToggleButton Add(object content,string tip,string? name=null)
 {
  var index=buttons.Count;var b=new ToggleButton{Content=content,ToolTip=tip,Template=Template,Padding=new(5,1,5,1),FontSize=11.5,Focusable=false,Foreground=Props.Text};if(name is not null)b.Name=name;
  b.Click+=(s,e)=>{b.IsChecked=index==selected;if(index!=selected){Selected=index;SelectionChanged?.Invoke(index);}};buttons.Add(b);Children.Add(b);return b;
 }
 internal void ClickForChecks(int index){Selected=index;SelectionChanged?.Invoke(index);}
}
