using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace ValorantMvm;

// The right-hand Properties editor: one vertical icon strip (Camera, Scene, Look, Overlays), one page at a time, a fixed header.
// Pages keep their own state when hidden; nothing is re-created on selection.
sealed class PropertiesHost : DockPanel
{
 static readonly ControlTemplate TabTemplate=(ControlTemplate)XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Grid Background="Transparent">
   <Border x:Name="B" Background="Transparent" CornerRadius="3" Margin="3,2,3,2"/>
   <Border x:Name="Bar" Width="2" HorizontalAlignment="Left" Background="#0E70E0" Visibility="Collapsed" Margin="0,6,0,6"/>
   <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
  </Grid>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#2A2A2A"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="#303030"/><Setter TargetName="Bar" Property="Visibility" Value="Visible"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 readonly StackPanel strip=new(){Width=38};readonly ScrollViewer scroller=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Name="PropertiesScroller"};
 readonly TextBlock title=new(){FontWeight=FontWeights.SemiBold,FontSize=12,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
 readonly List<(string Id,ToggleButton Tab,UIElement Page,string Title)> pages=[];string selected="";
 public event Action<string>? SelectionChanged;
 public string Selected=>selected;public string[] Ids=>[..pages.Select(p=>p.Id)];
 public PropertiesHost()
 {
  Name="PropertiesPanel";Background=Props.Ink("Panel",0xFF1C1C1C);
  var stripBorder=new Border{Child=strip,Background=TimelineInk.B(0xFF181818),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,0,1,0)};DockPanel.SetDock(stripBorder,Dock.Left);Children.Add(stripBorder);
  var header=new Border{Height=30,Background=Props.Ink("PanelHeader",0xFF262626),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,0,0,1),Child=title};DockPanel.SetDock(header,Dock.Top);Children.Add(header);
  Children.Add(scroller);
 }
 public void Add(string id,string glyph,string pageTitle,FrameworkElement page)
 {
  var icon=new TextBlock{Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=16,Foreground=Props.Text};
  var tab=new ToggleButton{Name="PropertiesTab"+id,Content=icon,Template=TabTemplate,Height=38,ToolTip=pageTitle,Focusable=false};tab.Click+=(s,e)=>Select(id);
  System.Windows.Automation.AutomationProperties.SetName(tab,pageTitle);strip.Children.Add(tab);pages.Add((id,tab,page,pageTitle));if(selected.Length==0)Select(id);
 }
 public void Select(string id)
 {
  var page=pages.FirstOrDefault(p=>p.Id==id);if(page.Page is null)return;foreach(var p in pages)p.Tab.IsChecked=p.Id==id;if(selected==id)return;
  selected=id;title.Text=page.Title;scroller.Content=page.Page;scroller.ScrollToTop();SelectionChanged?.Invoke(id);
 }
 internal UIElement Page(string id)=>pages.First(p=>p.Id==id).Page;
}

static class StudioChrome
{
 // A slim panel header: title on the left, small icon tools on the right.
 internal static Border Header(string title,params UIElement[] tools)
 {
  var dock=new DockPanel{LastChildFill=true};var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);foreach(var t in tools)right.Children.Add(t);dock.Children.Add(right);
  dock.Children.Add(new TextBlock{Text=title.ToUpperInvariant(),FontSize=10.5,FontWeight=FontWeights.SemiBold,Foreground=Props.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,0,0)});
  return new Border{Height=28,Background=Props.Ink("PanelHeader",0xFF262626),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,1,0,1),Child=dock};
 }
 internal static Button Icon(string glyph,string tip,Action action,string? name=null)
 {
  var b=new Button{Content=new TextBlock{Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=12},ToolTip=tip,Focusable=false,MinHeight=24,Padding=new(6,2,6,2),Margin=new(0,0,2,0)};if(name is not null)b.Name=name;
  b.Style=Application.Current?.TryFindResource("Tool") as Style;b.Click+=(s,e)=>action();return b;
 }
}
