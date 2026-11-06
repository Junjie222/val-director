using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ValorantMvm;

// Two-tab switch "Shot camera | Player camera" (UE5 dark theme). The selected tab gets a sliding background and an accent underline
// that glides to it and morphs to its width. Mouse: hover/press states, click selects. Keyboard (when focused): Left/Right, Home/End,
// Space/Enter toggles; the focus ring shows only for keyboard focus. Selected = 0 (Shot camera) or 1 (Player camera).
// Clicks never take keyboard focus, but Tab navigation or Focus() can, and then Space/arrows switch tabs. In a viewer whose Space/arrows
// are camera bindings, set Focusable=false (mouse still works; no key ever reaches the tabs) or disable the control while those keys are live.
public sealed class CameraTabs : Control
{
 public const int ShotCamera=0,PlayerCamera=1;
 static readonly string[] Names=["Shot camera","Player camera"],Glyphs=["",""];
 static readonly string[] Tips=["Shot camera: fly your own camera and keyframe a campath while the replay keeps playing.","Player camera: the selected player's recorded view (first person)."];
 static SolidColorBrush Solid(uint argb){var b=new SolidColorBrush(Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb));b.Freeze();return b;}
 static readonly Brush FrameBack=Solid(0xFF141414),FrameEdge=Solid(0xFF2C2C2C),FocusEdge=Solid(0xFF0E70E0),PillBack=Solid(0xFF2B2B2B),PillEdge=Solid(0xFF3A3A3A),HoverBack=Solid(0xFF262626),PressBack=Solid(0xFF1A1A1A),
  SelText=Solid(0xFFFFFFFF),SelectedIcon=Solid(0xFF5AA9FF),Idle=Solid(0xFF8C8C8C),Hovered=Solid(0xFFD4D4D4),Line=Solid(0xFF2A86F0),PillHover=Solid(0xFF313131),
  Glow=Freeze(new LinearGradientBrush(Color.FromArgb(0,14,112,224),Color.FromArgb(70,14,112,224),90));
 static Brush Freeze(Brush b){b.Freeze();return b;}
 readonly Border frame,pill;readonly Grid layers;readonly Border[] tabs=new Border[2];readonly TextBlock[] icons=new TextBlock[2],labels=new TextBlock[2];readonly StackPanel[] contents=new StackPanel[2];
 readonly Rectangle underline,glow;readonly TranslateTransform pillX=new(),lineX=new(),glowX=new();readonly ScaleTransform lineScale=new(1,1),glowScale=new(1,1);
 int selected,hover=-1,pressed=-1;bool keyboardCue,forceCue,placed;(double Pill,double X,double W) target=(double.NaN,double.NaN,double.NaN);
 public event Action<int>? SelectionChanged;
 public int Selected{get=>selected;set{var v=Math.Clamp(value,0,1);if(v==selected)return;selected=v;Refresh();Place(true);SelectionChanged?.Invoke(v);}}
 public CameraTabs()
 {
  Focusable=true;IsTabStop=true;FocusVisualStyle=null;SnapsToDevicePixels=true;
  var tabRow=new UniformGrid{Rows=1,Columns=2};
  for(var i=0;i<2;i++)
  {
   var index=i;icons[i]=new TextBlock{Text=Glyphs[i],FontFamily=new("Segoe MDL2 Assets"),FontSize=14,VerticalAlignment=VerticalAlignment.Center};
   labels[i]=new TextBlock{Text=Names[i],FontFamily=new("Segoe UI"),FontSize=12.5,FontWeight=FontWeights.SemiBold,Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
   contents[i]=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Children={icons[i],labels[i]}};
   tabs[i]=new Border{Background=Brushes.Transparent,CornerRadius=new(3),Padding=new(16,7,16,9),Cursor=Cursors.Hand,Child=contents[i],ToolTip=Tips[i]};
   tabs[i].MouseEnter+=(s,e)=>{hover=index;Refresh();};tabs[i].MouseLeave+=(s,e)=>{if(hover==index)hover=-1;if(pressed==index)pressed=-1;Refresh();};
   tabs[i].MouseLeftButtonDown+=(s,e)=>{pressed=index;Refresh();e.Handled=true;};
   tabs[i].MouseLeftButtonUp+=(s,e)=>{var click=pressed==index;pressed=-1;keyboardCue=false;if(click)Selected=index;Refresh();e.Handled=true;};
   tabRow.Children.Add(tabs[i]);
  }
  pill=new Border{HorizontalAlignment=HorizontalAlignment.Left,Background=PillBack,BorderBrush=PillEdge,BorderThickness=new(1),CornerRadius=new(3),RenderTransform=pillX,IsHitTestVisible=false};
  underline=new Rectangle{Width=1,Height=2,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Fill=Line,Margin=new(0,0,0,1),IsHitTestVisible=false,RenderTransform=new TransformGroup{Children={lineScale,lineX}}};
  glow=new Rectangle{Width=1,Height=10,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Fill=Glow,Margin=new(0,0,0,3),IsHitTestVisible=false,RenderTransform=new TransformGroup{Children={glowScale,glowX}}};
  layers=new Grid{Children={pill,glow,tabRow,underline}};
  frame=new Border{Background=FrameBack,BorderBrush=FrameEdge,BorderThickness=new(1),CornerRadius=new(4),Padding=new(2),Child=layers};
  AddVisualChild(frame);AddLogicalChild(frame);
  IsEnabledChanged+=(s,e)=>frame.Opacity=IsEnabled?1:.45;
  Refresh();
 }
 public void SetToolTip(int index,object? tip)=>tabs[Math.Clamp(index,0,1)].ToolTip=tip;
 protected override int VisualChildrenCount=>1;
 protected override Visual GetVisualChild(int index)=>index==0?frame:throw new ArgumentOutOfRangeException(nameof(index));
 protected override System.Collections.IEnumerator LogicalChildren=>new[]{frame}.GetEnumerator();
 protected override Size MeasureOverride(Size constraint){frame.Measure(constraint);return frame.DesiredSize;}
 protected override Size ArrangeOverride(Size size){frame.Arrange(new Rect(size));Place(false);return size;}
 // Where the indicator should sit for the selected tab, relative to the layer grid.
 internal (double Pill,double X,double W) TargetForChecks(int index)
 {
  var t=tabs[index];var c=contents[index];if(t.ActualWidth<=0)return(0,0,0);
  var tabLeft=t.TranslatePoint(new Point(),layers).X;var left=c.TranslatePoint(new Point(),layers).X;return(tabLeft,left-6,c.ActualWidth+12);
 }
 internal (double Pill,double X,double W) IndicatorForChecks=>(pillX.X,lineX.X,lineScale.ScaleX);internal bool IndicatorAnimatingForChecks=>lineX.HasAnimatedProperties;
 internal Border TabForChecks(int index)=>tabs[index];
 internal void HoverForChecks(int index){hover=index;Refresh();}
 internal void KeyboardCueForChecks(bool on){forceCue=on;Refresh();}
 void Place(bool animate)
 {
  if(tabs[0].ActualWidth<=0)return;var t=TargetForChecks(selected);
  if(pill.Width!=tabs[0].ActualWidth||pill.Height!=tabs[0].ActualHeight){pill.Width=tabs[0].ActualWidth;pill.Height=tabs[0].ActualHeight;}
  if(!animate&&placed&&t==target)return;target=t;
  void Go(DependencyObject o,DependencyProperty p,double to,int ms)
  {
   if(!animate||!placed){((IAnimatable)o).BeginAnimation(p,null);o.SetValue(p,to);return;}
   ((IAnimatable)o).BeginAnimation(p,new DoubleAnimation(to,new Duration(TimeSpan.FromMilliseconds(ms))){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}},HandoffBehavior.SnapshotAndReplace);
  }
  Go(pillX,TranslateTransform.XProperty,t.Pill,240);Go(lineX,TranslateTransform.XProperty,t.X,260);Go(lineScale,ScaleTransform.ScaleXProperty,t.W,260);
  Go(glowX,TranslateTransform.XProperty,t.X,300);Go(glowScale,ScaleTransform.ScaleXProperty,t.W,300);placed=true;
 }
 void Refresh()
 {
  for(var i=0;i<2;i++)
  {
   var isSelected=i==selected;labels[i].Foreground=isSelected?SelText:hover==i?Hovered:Idle;icons[i].Foreground=isSelected?SelectedIcon:hover==i?Hovered:Idle;
   tabs[i].Background=pressed==i?PressBack:hover==i&&!isSelected?HoverBack:Brushes.Transparent;
  }
  pill.Background=hover==selected?PillHover:PillBack;frame.BorderBrush=keyboardCue&&IsKeyboardFocused||forceCue?FocusEdge:FrameEdge;
 }
 protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnGotKeyboardFocus(e);keyboardCue=InputManager.Current.MostRecentInputDevice is KeyboardDevice;Refresh();}
 protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnLostKeyboardFocus(e);keyboardCue=false;Refresh();}
 protected override void OnKeyDown(KeyEventArgs e)
 {
  base.OnKeyDown(e);if(e.Handled||Keyboard.Modifiers!=ModifierKeys.None)return;
  int? next=e.Key switch{Key.Left=>0,Key.Right=>1,Key.Home=>0,Key.End=>1,Key.Space or Key.Enter=>1-selected,_=>null};
  if(next is not { } n)return;keyboardCue=true;Selected=n;Refresh();e.Handled=true;
 }
}
