using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace ValorantMvm;

// Controls & keybinds in the UE5 editor theme. Every action shows up to two binding chips: click one,
// then press a key or mouse button (Mouse 3/4/5); Esc cancels, Backspace clears (on an empty binding it records Backspace itself, so the
// key can move between actions). Ctrl/Alt/Shift released on their own record a modifier-only binding. Conflicts are shown inline and
// block Save; nothing changes until Save, which applies and writes keybinds.json. The height is fixed after the first layout, so notes
// and conflicts scroll inside the window instead of pushing the footer off the screen. Size and position follow the work area of the
// owner's monitor: 1060 DIP wide in two columns, narrower down to WorkArea-24 and one column below 960, never taller than WorkArea-24.
sealed class KeybindsDialog : Window
{
 const double ChipWidth=116,FullWidth=1060,TwoColumnMinWidth=960,OneColumnMaxWidth=680;
 // Checks only: the work area to lay out for (DIP) instead of the owner's monitor, e.g. 960x576 for 1920x1200 at 200 %.
 internal static Rect? WorkAreaForChecks;
 readonly Rect area;internal bool OneColumn {get;}
 readonly Dictionary<KeyAction,InputBinding?[]> draft=[];readonly Dictionary<(KeyAction Action,int Slot),Button> chips=[];
 readonly Dictionary<KeyAction,TextBlock> notes=[],hintLines=[];readonly Dictionary<KeyAction,FrameworkElement> labelPanels=[];readonly Dictionary<KeyAction,Button> resets=[];
 readonly Slider speed,look;readonly TextBlock speedText,lookText,status,tip;readonly Button save,restore;readonly StackPanel confirm;readonly NameScope names=new();
 (KeyAction Action,int Slot)? recording;string? pendingModifier;HashSet<(KeyAction,int)> bad=[];double speedValue,lookValue;
 internal bool IsRecording=>recording is not null;internal (KeyAction Action,int Slot)? RecordingSlot=>recording;internal bool Saved {get;private set;}
 internal bool CanSave=>save.IsEnabled;internal string StatusText=>status.Text;internal double DraftFlySpeed=>speedValue;internal double DraftLook=>lookValue;
 internal string? NoteFor(KeyAction a)=>notes[a].Visibility==Visibility.Visible?notes[a].Text:null;internal bool ChipConflict(KeyAction a,int slot)=>bad.Contains((a,slot));
 internal IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> Draft=>DraftMap();internal string TipText=>tip.Text;internal bool ConfirmOpen=>confirm.Visibility==Visibility.Visible;
 internal string? HintFor(KeyAction a)=>hintLines[a].Visibility==Visibility.Visible?hintLines[a].Text:null;internal string? DetailFor(KeyAction a)=>labelPanels[a].ToolTip as string;
 static Brush Res(string key)=>(Brush)Application.Current.FindResource(key);
 static SolidColorBrush Hex(string hex){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));b.Freeze();return b;}
 static readonly Brush ChipFill=Hex("#2B2B2B"),ChipEdge=Hex("#4A4A4A"),ChipHover=Hex("#363636"),ChipHoverEdge=Hex("#8C8C8C"),ChipText=Hex("#E6E6E6"),EmptyEdge=Hex("#333333"),
  ConflictFill=Hex("#3B1F1D"),ConflictEdge=Hex("#D9534F"),ConflictText=Hex("#FF9A8F"),Warn=Hex("#F0A330"),WarnFill=Hex("#33291A"),RowHover=Hex("#242424"),GroupFill=Hex("#191919");
 static readonly ControlTemplate chipTemplate=(ControlTemplate)XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='4' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></ControlTemplate>");
 static FontFamily Icons=>(FontFamily)Application.Current.FindResource("Icons");
 static TextBlock Text(string text,double size=12,Brush? brush=null,bool bold=false)=>new(){Text=text,FontSize=size,Foreground=brush??Res("Text"),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
 T Named<T>(string name,T element) where T:FrameworkElement{element.Name=name;names.RegisterName(name,element);return element;}
 public KeybindsDialog(Window? owner)
 {
  if(owner is not null)Owner=owner;Title="Controls & keybinds";SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;Background=Res("Panel");
  area=WorkAreaForChecks??(owner is not null&&!NativePlacement.Offscreen?MonitorWorkArea(owner):null)??SystemParameters.WorkArea;
  var fit=Math.Max(320,area.Width-24);OneColumn=fit<TwoColumnMinWidth;var width=OneColumn?Math.Min(fit,OneColumnMaxWidth):Math.Min(fit,FullWidth);Width=width;
  MaxHeight=Math.Max(200,area.Height-24);UseLayoutRounding=true;
  Loaded+=(s,e)=>
  {
   if(SizeToContent==SizeToContent.Manual)return;var h=ActualHeight;SizeToContent=SizeToContent.Manual;Height=h;
   if(!NativePlacement.Offscreen&&double.IsFinite(Left)&&double.IsFinite(Top)){var p=ClampInto(area,new Rect(Left,Top,ActualWidth,h));Left=p.X;Top=p.Y;}// CenterOwner can hang off a screen edge
  };
  if(NativePlacement.Offscreen){WindowStartupLocation=WindowStartupLocation.Manual;Left=NativePlacement.Left;Top=NativePlacement.Top;ShowActivated=false;}
  else WindowStartupLocation=owner is null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;
  NameScope.SetNameScope(this,names);
  foreach(var a in Enum.GetValues<KeyAction>()){var l=Keybinds.Get(a);draft[a]=[l.Count>0?l[0]:null,l.Count>1?l[1]:null];}
  speedValue=Keybinds.FlySpeedCmS;lookValue=Keybinds.LookSensitivity;
  var root=new DockPanel();Content=root;
  // Header.
  var header=new Border{Background=Res("PanelHeader"),Padding=new(20,12,20,12),BorderBrush=Res("Divider"),BorderThickness=new(0,0,0,1)};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
  var head=new StackPanel();header.Child=head;
  head.Children.Add(Text("MAKE THE CONTROLS YOURS",10.5,Res("Accent"),true));
  head.Children.Add(new TextBlock{Text="Controls & keybinds",FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=Hex("#F2F2F2"),Margin=new(0,1,0,3)});
  head.Children.Add(Text("Click a binding, then press a key or a mouse button (Mouse 3, 4 or 5). Esc cancels, Backspace clears (on an empty binding it binds Backspace). Conflicts show up here before saving.",11.5,Res("Muted")));
  var fixedLine=Text("Always: hold right mouse to fly-look  ·  left click / drag selects and scrubs  ·  on the timeline, wheel zooms and right-drag pans  ·  Esc goes back. These can't be rebound.",11,Hex("#6F6F6F"));fixedLine.Margin=new(0,2,0,0);head.Children.Add(fixedLine);
  if(Keybinds.LoadWarning is { } warning)
  {var banner=new Border{Background=WarnFill,BorderBrush=Warn,BorderThickness=new(1),CornerRadius=new(3),Padding=new(10,6,10,6),Margin=new(0,10,0,0),Child=Text(warning,11.5,Warn)};head.Children.Add(Named("KeybindsLoadWarning",banner));}
  // Footer: restore (with inline confirm) | status | Cancel Save.
  var footer=new Border{Background=Res("PanelHeader"),Padding=new(20,10,20,12),BorderBrush=Res("Divider"),BorderThickness=new(0,1,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
  var foot=new Grid();foot.ColumnDefinitions.Add(new(){Width=GridLength.Auto});foot.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});foot.ColumnDefinitions.Add(new(){Width=GridLength.Auto});footer.Child=foot;
  restore=Named("RestoreDefaults",new Button{Content="Restore defaults…",ToolTip="Every binding, the fly speed and the look sensitivity back to the defaults (asks first)"});foot.Children.Add(restore);
  confirm=new StackPanel{Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};
  var ask=Text("Restore every default binding, fly speed and sensitivity?",12,Warn);ask.MaxWidth=Math.Max(140,width-470);ask.VerticalAlignment=VerticalAlignment.Center;ask.Margin=new(0,0,10,0);confirm.Children.Add(ask);
  var yes=Named("ConfirmRestore",new Button{Content="Restore",MinWidth=80});var no=Named("KeepBindings",new Button{Content="Keep mine",MinWidth=80});confirm.Children.Add(yes);confirm.Children.Add(no);foot.Children.Add(confirm);
  status=Named("KeybindsStatus",new TextBlock{FontSize=11.5,Foreground=Res("Muted"),TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,MaxHeight=OneColumn?50:34,VerticalAlignment=VerticalAlignment.Center,Margin=new(14,0,14,0)});Grid.SetColumn(status,1);foot.Children.Add(status);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal};Grid.SetColumn(buttons,2);foot.Children.Add(buttons);
  var cancel=Named("CancelKeybinds",new Button{Content="Cancel",MinWidth=90});save=Named("SaveKeybinds",new Button{Content="Save",MinWidth=110,Margin=new(0),Style=(Style)Application.Current.FindResource("Primary")});buttons.Children.Add(cancel);buttons.Children.Add(save);
  restore.Click+=(s,e)=>{StopRecording(null);restore.Visibility=Visibility.Collapsed;confirm.Visibility=Visibility.Visible;status.Visibility=Visibility.Collapsed;};
  no.Click+=(s,e)=>CloseConfirm();
  yes.Click+=(s,e)=>{foreach(var a in Enum.GetValues<KeyAction>()){var d=Keybinds.Defaults[a];draft[a]=[d.Count>0?d[0]:null,d.Count>1?d[1]:null];}speed!.Value=Math.Log10(Keybinds.DefaultFlySpeedCmS);look!.Value=Math.Log10(Keybinds.DefaultLookSensitivity);CloseConfirm();Refresh("Defaults restored here. Press Save to keep them.");};
  cancel.Click+=(s,e)=>Finish(false);save.Click+=(s,e)=>SaveClick();
  // Body: two columns of UE details-panel categories (one on a narrow work area).
  var body=new Grid{Margin=new(16,12,16,8)};body.ColumnDefinitions.Add(new());if(!OneColumn){body.ColumnDefinitions.Add(new(){Width=new GridLength(14)});body.ColumnDefinitions.Add(new());}
  var scroller=Named("KeybindsScroll",new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body,Focusable=false});root.Children.Add(scroller);
  // When the scrollbar appears (many conflict notes, high DPI) it takes the right gutter instead of squeezing both columns, so nothing jumps.
  scroller.ScrollChanged+=(s,e)=>{if(e.ViewportWidthChange==0&&e.ExtentHeightChange==0&&e.ViewportHeightChange==0)return;var right=Math.Max(0,16-(scroller.ActualWidth-scroller.ViewportWidth));if(Math.Abs(body.Margin.Right-right)>.5)body.Margin=new(16,12,right,8);};
  var left=new StackPanel();var right=new StackPanel();body.Children.Add(left);if(!OneColumn){Grid.SetColumn(right,2);body.Children.Add(right);}
  foreach(var (name,actions) in Keybinds.Groups){var column=name=="Camera"||OneColumn?left:right;column.Children.Add(Group(name,actions,column.Children.Count==0));}
  // Free camera: fly speed (log 10..20000 cm/s) and look sensitivity (log 0.1..4).
  var fly=new StackPanel();
  speed=Named("FlySpeed",new Slider{Minimum=Math.Log10(Keybinds.MinFlySpeedCmS),Maximum=Math.Log10(Keybinds.MaxFlySpeedCmS),Value=Math.Log10(speedValue),VerticalAlignment=VerticalAlignment.Center,SmallChange=Math.Log10(Keybinds.FlySpeedStep),LargeChange=Math.Log10(Keybinds.FlySpeedStep)});
  look=Named("LookSensitivity",new Slider{Minimum=Math.Log10(Keybinds.MinLookSensitivity),Maximum=Math.Log10(Keybinds.MaxLookSensitivity),Value=Math.Log10(lookValue),VerticalAlignment=VerticalAlignment.Center,SmallChange=.05,LargeChange=.1});
  speedText=Text("",12,null,true);lookText=Text("",12,null,true);
  fly.Children.Add(SliderRow("Fly speed",FormattableString.Invariant($"{Keybinds.MinFlySpeedCmS:0}–{Keybinds.MaxFlySpeedCmS:0} cm/s · default {Keybinds.DefaultFlySpeedCmS:0}"),speed,speedText));
  fly.Children.Add(SliderRow("Look sensitivity",FormattableString.Invariant($"Mouse and arrow look · default {Keybinds.DefaultLookSensitivity:0.00}×"),look,lookText));
  speed.ValueChanged+=(s,e)=>{speedValue=Keybinds.ClampSpeed(Math.Round(Math.Pow(10,speed.Value)));speedText.Text=FormattableString.Invariant($"{speedValue:0} cm/s");Refresh();};
  look.ValueChanged+=(s,e)=>{lookValue=Keybinds.ClampLook(Math.Round(Math.Pow(10,look.Value),2));lookText.Text=FormattableString.Invariant($"{lookValue:0.00}×");Refresh();};
  speedText.Text=FormattableString.Invariant($"{speedValue:0} cm/s");lookText.Text=FormattableString.Invariant($"{lookValue:0.00}×");
  tip=Named("FlyLookTip",Text("",11,Res("Muted")));tip.Margin=new(6,6,6,2);fly.Children.Add(tip);
  left.Children.Insert(1,Category("Free camera",fly));// right after Camera, in either layout
  Refresh();
 }
 // Keeps a window inside a work area (top-left wins when it is larger than the area).
 internal static Point ClampInto(Rect work,Rect window)=>new(Math.Max(work.Left,Math.Min(window.Left,work.Right-window.Width)),Math.Max(work.Top,Math.Min(window.Top,work.Bottom-window.Height)));
 // The work area (DIP) of the monitor nearest to a shown window, or null when it has no handle yet.
 internal static Rect? MonitorWorkArea(Window window)
 {
  if(PresentationSource.FromVisual(window) is not HwndSource {CompositionTarget:{ } target} source)return null;
  var monitor=MonitorFromWindow(source.Handle,2);var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};// 2 = MONITOR_DEFAULTTONEAREST
  if(monitor==0||!GetMonitorInfo(monitor,ref info))return null;var m=target.TransformFromDevice;
  return new Rect(m.Transform(new Point(info.Work.Left,info.Work.Top)),m.Transform(new Point(info.Work.Right,info.Work.Bottom)));
 }
 [StructLayout(LayoutKind.Sequential)]struct Win32Rect{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]struct MonitorInfo{public int Size;public Win32Rect Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]static extern nint MonitorFromWindow(nint hwnd,uint flags);
 [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
 static FrameworkElement Category(string header,UIElement content)=>new Border{BorderBrush=Hex("#0D0D0D"),BorderThickness=new(1),Background=GroupFill,Margin=new(0,0,0,8),Child=new Expander{Header=header,Content=content}};
 FrameworkElement SliderRow(string label,string hint,Slider slider,TextBlock value)
 {
  var g=new Grid{Margin=new(6,4,4,6)};g.ColumnDefinitions.Add(new(){Width=new GridLength(176)});g.ColumnDefinitions.Add(new());g.ColumnDefinitions.Add(new(){Width=new GridLength(86)});
  var l=new StackPanel{VerticalAlignment=VerticalAlignment.Center};l.Children.Add(Text(label,12));l.Children.Add(Text(hint,10.5,Res("Muted")));g.Children.Add(l);
  Grid.SetColumn(slider,1);g.Children.Add(slider);value.HorizontalAlignment=HorizontalAlignment.Right;value.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(value,2);g.Children.Add(value);return g;
 }
 FrameworkElement Group(string name,KeyAction[] actions,bool columnHeaders)
 {
  var rows=new StackPanel();
  var top=new Grid{Margin=new(6,0,0,2),Visibility=columnHeaders?Visibility.Visible:Visibility.Collapsed};Columns(top);var a1=Text("ACTION",10,Res("Muted"),true);var p=Text("PRIMARY",10,Res("Muted"),true);var s2=Text("SECONDARY",10,Res("Muted"),true);
  p.Margin=s2.Margin=new(10,0,0,0);Grid.SetColumn(p,1);Grid.SetColumn(s2,2);top.Children.Add(a1);top.Children.Add(p);top.Children.Add(s2);rows.Children.Add(top);
  foreach(var a in actions)rows.Children.Add(Row(a));
  return Category(name,rows);
 }
 static void Columns(Grid g){g.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});g.ColumnDefinitions.Add(new(){Width=new GridLength(ChipWidth+6)});g.ColumnDefinitions.Add(new(){Width=new GridLength(ChipWidth+6)});g.ColumnDefinitions.Add(new(){Width=new GridLength(28)});}
 FrameworkElement Row(KeyAction a)
 {
  var grid=new Grid();Columns(grid);grid.RowDefinitions.Add(new(){Height=GridLength.Auto});grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
  var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(6,1,8,1),Background=Brushes.Transparent};var main=Text(Keybinds.Label(a),12);main.TextWrapping=TextWrapping.NoWrap;main.TextTrimming=TextTrimming.CharacterEllipsis;label.Children.Add(main);
  var h=Text("",10.5,Res("Muted"));h.TextWrapping=TextWrapping.NoWrap;h.TextTrimming=TextTrimming.CharacterEllipsis;h.Visibility=Visibility.Collapsed;label.Children.Add(h);hintLines[a]=h;labelPanels[a]=label;// text from the draft (Refresh)
  grid.Children.Add(label);
  for(var slot=0;slot<2;slot++)
  {
   var key=(a,slot);var chip=Named($"Chip_{a}_{slot}",new Button{Template=chipTemplate,Width=ChipWidth,Height=22,Padding=new(6,0,6,0),Margin=new(6,1,0,1),Cursor=Cursors.Hand,FocusVisualStyle=null,VerticalAlignment=VerticalAlignment.Center});
   chip.Click+=(s,e)=>StartRecording(key.a,key.slot);chip.MouseEnter+=(s,e)=>Paint(key);chip.MouseLeave+=(s,e)=>Paint(key);Grid.SetColumn(chip,1+slot);grid.Children.Add(chip);chips[key]=chip;
  }
  var reset=Named($"Reset_{a}",new Button{Template=chipTemplate,Width=22,Height=22,Margin=new(5,0,0,0),Padding=new(0),Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,Cursor=Cursors.Hand,FocusVisualStyle=null,
   Content=new TextBlock{Text="",FontFamily=Icons,FontSize=11,Foreground=Res("Key")},ToolTip=$"Restore the default for {Keybinds.Label(a)} ({DescribeList(Keybinds.Defaults[a])})"});
  reset.Click+=(s,e)=>{StopRecording(null);var d=Keybinds.Defaults[a];draft[a]=[d.Count>0?d[0]:null,d.Count>1?d[1]:null];Refresh();};Grid.SetColumn(reset,3);grid.Children.Add(reset);resets[a]=reset;
  var note=new TextBlock{FontSize=11,Foreground=ConflictText,TextWrapping=TextWrapping.Wrap,Margin=new(6,0,6,4),Visibility=Visibility.Collapsed};Grid.SetRow(note,1);Grid.SetColumnSpan(note,4);grid.Children.Add(note);notes[a]=note;
  var row=new Border{Child=grid,Background=Brushes.Transparent,CornerRadius=new(3)};row.MouseEnter+=(s,e)=>row.Background=RowHover;row.MouseLeave+=(s,e)=>row.Background=Brushes.Transparent;
  return row;
 }
 static string DescribeList(IReadOnlyList<InputBinding> list)=>list.Count==0?"unbound":string.Join(" / ",list.Select(Keybinds.DescribeBinding));
 void Paint((KeyAction Action,int Slot) key)
 {
  var chip=chips[key];var b=draft[key.Action][key.Slot];var hover=chip.IsMouseOver;var rec=recording==key;var conflict=bad.Contains(key);
  chip.Background=rec?Res("Selection"):conflict?ConflictFill:b is null?Brushes.Transparent:hover?ChipHover:ChipFill;
  chip.BorderBrush=rec?Res("Accent"):conflict?ConflictEdge:hover?ChipHoverEdge:b is null?EmptyEdge:ChipEdge;
  var fg=rec?Brushes.White:conflict?ConflictText:b is null?Res("Muted"):ChipText;var panel=new StackPanel{Orientation=Orientation.Horizontal};
  if(b is {IsMouse:true}&&!rec)panel.Children.Add(new TextBlock{Text="",FontFamily=Icons,FontSize=11,Foreground=fg,Margin=new(0,0,5,0),VerticalAlignment=VerticalAlignment.Center});
  var text=rec?(pendingModifier is { } m?m+" + …":"Press a key…"):b is null?"+":Keybinds.DescribeBinding(b);
  panel.Children.Add(new TextBlock{Text=text,FontSize=b is null&&!rec?13:11.5,FontWeight=b is null&&!rec?FontWeights.Normal:FontWeights.SemiBold,Foreground=fg,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
  chip.Content=panel;var label=Keybinds.Label(key.Action);
  chip.ToolTip=rec?(b is null?"Press a key or mouse button (Mouse 3, 4, 5); Backspace binds Backspace here. Esc cancels.":"Press a key or mouse button (Mouse 3, 4, 5). Esc cancels, Backspace clears."):b is null?$"Add a binding for {label}":$"{label}: {Keybinds.DescribeBinding(b)}. Click to change it.";
 }
 IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> DraftMap()=>draft.ToDictionary(p=>p.Key,p=>(IReadOnlyList<InputBinding>)p.Value.Where(b=>b is not null).Select(b=>b!).ToArray());
 static bool Same(IReadOnlyList<InputBinding> a,IReadOnlyList<InputBinding> b)=>a.SequenceEqual(b);
 void Refresh(string? message=null)
 {
  var problems=Keybinds.Problems(draft.SelectMany(p=>p.Value.Select((b,i)=>(Action:p.Key,Slot:i,Binding:b))).Where(e=>e.Binding is not null).Select(e=>(e.Action,e.Slot,e.Binding!)));
  bad=problems.Select(p=>(p.Action,p.Slot)).ToHashSet();foreach(var key in chips.Keys)Paint(key);
  foreach(var (a,note) in notes){var mine=problems.Where(p=>p.Action==a).Select(p=>p.Message).Distinct().ToArray();note.Text=string.Join("\n",mine);note.Visibility=mine.Length>0?Visibility.Visible:Visibility.Collapsed;}
  var map=DraftMap();foreach(var (a,reset) in resets)reset.Visibility=Same(map[a],Keybinds.Defaults[a])?Visibility.Hidden:Visibility.Visible;
  foreach(var (a,h) in hintLines){var hint=Keybinds.Hint(a,map[a]);h.Text=hint??"";h.Visibility=hint is null?Visibility.Collapsed:Visibility.Visible;labelPanels[a].ToolTip=Keybinds.Detail(a,map[a]);}
  tip.Text=Tip(map);
  save.IsEnabled=problems.Count==0&&recording is null;var live=Keybinds.Snapshot();
  var changed=map.Any(p=>!Same(p.Value,live[p.Key]))||Math.Abs(speedValue-Keybinds.FlySpeedCmS)>.5||Math.Abs(lookValue-Keybinds.LookSensitivity)>.005;
  var conflicts=problems.Select(p=>p.Message).Distinct().ToArray();
  (status.Text,status.Foreground)=recording is { } r?($"Recording {Keybinds.Label(r.Action)} ({(r.Slot==0?"primary":"secondary")}): press a key or mouse button. "+(draft[r.Action][r.Slot] is null?"Backspace binds Backspace here (nothing to clear). Esc cancels.":"Esc cancels, Backspace clears."),Res("Text")):
   message is not null?(message,Res("Muted")):
   conflicts.Length>0?((conflicts.Length==1?"1 conflict":$"{conflicts.Length} conflicts")+" to fix before saving. The bindings are marked in red.",ConflictText):
   changed?("Unsaved changes. Press Save to keep them.",Warn):("No conflicts. Nothing has changed yet.",Res("Muted"));
 }
 void CloseConfirm(){confirm.Visibility=Visibility.Collapsed;restore.Visibility=Visibility.Visible;status.Visibility=Visibility.Visible;}
 // The free-camera tip names the Ctrl / Alt / Shift the draft binds on their own (to hold actions), with a real shortcut as the example.
 static string Tip(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> map)
 {
  var alone=new[]{"Ctrl","Alt","Shift"}.Where(m=>map.Any(p=>Keybinds.IsHoldAction(p.Key)&&p.Value.Any(b=>b.Input==m))).ToArray();
  if(alone.Length==0)return "Fly = hold the right mouse button, or fly mode (Hide / show UI in the Shot camera). No Ctrl, Alt or Shift is bound on its own, so they only ever work as shortcut modifiers.";
  var one=alone.Length==1;var names=one?alone[0]:string.Join(", ",alone[..^1])+" and "+alone[^1];
  var steering=alone.Aggregate(ModifierKeys.None,(m,t)=>m|(t=="Ctrl"?ModifierKeys.Control:t=="Alt"?ModifierKeys.Alt:ModifierKeys.Shift));
  var examples=map.Where(p=>!Keybinds.IsHoldAction(p.Key)).SelectMany(p=>p.Value.Where(b=>(b.Modifiers&steering)!=ModifierKeys.None).Select(b=>(Action:p.Key,Binding:b))).OrderBy(x=>x.Action==KeyAction.Save?0:1).ThenBy(x=>x.Action).ToArray();
  var text=$"Fly = hold the right mouse button, or fly mode (Hide / show UI in the Shot camera). While flying, {names} on {(one?"its":"their")} own steer{(one?"s":"")} and shortcuts that use {(one?"it":"them")} don't fire.";
  return examples.Length==0?text:text+$" Otherwise {Keybinds.DescribeBinding(examples[0].Binding)} is {Keybinds.Label(examples[0].Action)} and never moves the camera.";
 }
 // Recording (public to the checks so they can drive it with exact modifiers instead of the physical keyboard state).
 internal void StartRecording(KeyAction a,int slot){CloseConfirm();recording=(a,slot);pendingModifier=null;Refresh();}
 void StopRecording(string? message){if(recording is null)return;recording=null;pendingModifier=null;Refresh(message);}
 void Set(InputBinding? binding){if(recording is not { } r)return;draft[r.Action][r.Slot]=binding;recording=null;pendingModifier=null;}
 internal void Press(Key key,ModifierKeys mods)
 {
  if(recording is not { } r)return;mods&=ModifierKeys.Control|ModifierKeys.Alt|ModifierKeys.Shift;
  if(key==Key.Escape){StopRecording("Cancelled. The binding is unchanged.");return;}
  if(Keybinds.FromKey(key,ModifierKeys.None) is {IsModifierOnly:true} m){pendingModifier=m.Input;Paint(r);Refresh();status.Text=$"Release {m.Input} to bind it on its own, or press a key for {m.Input}+key.";return;}
  if(key==Key.Back&&mods==ModifierKeys.None&&draft[r.Action][r.Slot] is not null){Set(null);Refresh($"Cleared the {(r.Slot==0?"primary":"secondary")} binding of {Keybinds.Label(r.Action)}.");return;}
  if(Keybinds.FromKey(key,mods) is not { } b){status.Text=$"{key} can't be bound. Try another key, or Esc to cancel.";status.Foreground=ConflictText;return;}
  Set(b);Refresh();
 }
 internal void Release(Key key)
 {
  if(recording is null||pendingModifier is null)return;
  if(Keybinds.FromKey(key,ModifierKeys.None) is {IsModifierOnly:true} m&&m.Input==pendingModifier){Set(m);Refresh();}
 }
 internal void PressMouse(MouseButton button,ModifierKeys mods)
 {
  if(recording is null)return;
  if(Keybinds.FromMouse(button,mods) is not { } b){StopRecording("Left and right click stay reserved for the viewport, so they can't be bound.");return;}
  Set(b);Refresh();
 }
 protected override void OnPreviewKeyDown(KeyEventArgs e)
 {
  var key=Keybinds.RealKey(e);
  if(recording is null){if(key==Key.Escape){if(ConfirmOpen)CloseConfirm();else Finish(false);e.Handled=true;return;}base.OnPreviewKeyDown(e);return;}
  e.Handled=true;if(!e.IsRepeat)Press(key,e.KeyboardDevice.Modifiers);
 }
 protected override void OnPreviewKeyUp(KeyEventArgs e){if(recording is null){base.OnPreviewKeyUp(e);return;}e.Handled=true;Release(Keybinds.RealKey(e));}
 protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
 {
  if(recording is null){base.OnPreviewMouseDown(e);return;}
  if(e.ChangedButton is MouseButton.Middle or MouseButton.XButton1 or MouseButton.XButton2){PressMouse(e.ChangedButton,Keyboard.Modifiers);e.Handled=true;return;}
  StopRecording(e.ChangedButton==MouseButton.Right?"Left and right click stay reserved for the viewport, so they can't be bound.":null);// a left click elsewhere just cancels; on a chip it starts that one
  if(e.ChangedButton==MouseButton.Right)e.Handled=true;else base.OnPreviewMouseDown(e);
 }
 protected override void OnDeactivated(EventArgs e){StopRecording(null);base.OnDeactivated(e);}
 internal void SaveClick()
 {
  StopRecording(null);var before=Keybinds.Snapshot();var speedBefore=Keybinds.FlySpeedCmS;var lookBefore=Keybinds.LookSensitivity;
  if(Keybinds.Apply(DraftMap(),speedValue,lookValue) is { } error){status.Text=error;status.Foreground=ConflictText;return;}
  // All or nothing: when keybinds.json can't be written the live controls go back to what they were, so Cancel / Esc (false) stays true.
  try{Keybinds.Save();}
  catch(Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
  {_=Keybinds.Apply(before,speedBefore,lookBefore);Refresh();status.Text=$"keybinds.json could not be written ({writeError.Message.TrimEnd('.')}). Your controls were not changed: Save again, or Cancel.";status.Foreground=ConflictText;return;}
  Saved=true;Finish(true);
 }
 void Finish(bool ok){try{DialogResult=ok;}catch(InvalidOperationException){Close();}}
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
 protected override void OnSourceInitialized(EventArgs e){base.OnSourceInitialized(e);try{var dark=1;_=DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref dark,sizeof(int));}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}}
}
