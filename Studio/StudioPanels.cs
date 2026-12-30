using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Input;

namespace ValorantMvm;

// The right-hand Properties editor: a column of named categories (Camera, Look, World, Objects, Skins, Overlays, Sound) beside one page at a
// time. Clicking the open category folds the page away, so only the column stays and the viewer gets the room.
// Pages keep their own state when hidden; nothing is re-created on selection.
sealed class PropertiesHost : DockPanel
{
 static readonly ControlTemplate TabTemplate=(ControlTemplate)XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Grid Background="Transparent">
   <Border x:Name="B" Background="Transparent" CornerRadius="4" Margin="4,2,4,2"/>
   <Border x:Name="Bar" Width="2" HorizontalAlignment="Left" Background="#0E70E0" Visibility="Collapsed" Margin="0,8,0,8"/>
   <ContentPresenter x:Name="C" HorizontalAlignment="Center" VerticalAlignment="Center" Opacity=".62"/>
  </Grid>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#2A2A2A"/><Setter TargetName="C" Property="Opacity" Value="1"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="#303030"/><Setter TargetName="Bar" Property="Visibility" Value="Visible"/><Setter TargetName="C" Property="Opacity" Value="1"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 internal const double RailWidth=62;readonly StackPanel strip=new(){Width=RailWidth};readonly TextBlock pageTitle=new(){FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Props.Text,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,8,0)};readonly Border header;bool folded;readonly ScrollViewer scroller=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Name="PropertiesScroller"};
 readonly List<(string Id,ToggleButton Tab,UIElement Page,string Title)> pages=[];string selected="";
 public event Action<string>? SelectionChanged;public event Action? CollapsedChanged;
 // Raised before a search result is shown, so a setting that belongs to the other camera can be brought up first.
 internal event Action<FrameworkElement>? Revealing;
 // Only the category column shows.
 public bool Collapsed{get=>folded;set{if(folded==value)return;folded=value;header.Visibility=scroller.Visibility=value?Visibility.Collapsed:Visibility.Visible;foreach(var p in pages)p.Tab.IsChecked=!value&&p.Id==selected;CollapsedChanged?.Invoke();}}
 public string Selected=>selected;public string[] Ids=>[..pages.Select(p=>p.Id)];
 public PropertiesHost()
 {
  Name="PropertiesPanel";Focusable=true;KeyboardNavigation.SetIsTabStop(this,false);Background=Props.Ink("Panel",0xFF1C1C1C);
  var stripBorder=new Border{Child=strip,Background=TimelineInk.B(0xFF181818),Padding=new(0,4,0,4),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(1,0,0,0)};DockPanel.SetDock(stripBorder,Dock.Right);Children.Add(stripBorder);
  var find=BuildSearch();find.Width=150;DockPanel.SetDock(find,Dock.Right);var bar=new DockPanel{Children={find,pageTitle}};
  header=new Border{Height=34,Background=Props.Ink("PanelHeader",0xFF262626),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,0,0,1),Child=bar};DockPanel.SetDock(header,Dock.Top);Children.Add(header);
  Children.Add(scroller);
 }
 // ---- search: type part of any property, section or command name; Up/Down pick, Enter (or a click) jumps there.
 internal sealed record SearchHit(string PageId,string PageTitle,string Section,string Label,FrameworkElement Target,Expander[] Sections)
 {public string Path=>Section.Length>0?PageTitle+" › "+Section:PageTitle;public override string ToString()=>Label+"  —  "+Path;}
 readonly TextBox search=new(){Name="PropertiesSearch",BorderThickness=new(0),Background=Brushes.Transparent,FontSize=11.5,Padding=new(0),VerticalContentAlignment=VerticalAlignment.Center,MinHeight=0};
 readonly TextBlock placeholder=new(){Text="Find a setting",FontSize=11.5,Margin=new(2,0,0,0),IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center};
 readonly ListBox results=new(){Name="PropertiesSearchResults",MaxHeight=320,BorderThickness=new(0),Background=Brushes.Transparent,Focusable=false};readonly Popup popup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom};
 internal IReadOnlyList<SearchHit> LastResults {get;private set;}=[];internal SearchHit? LastJump {get;private set;}
 FrameworkElement BuildSearch()
 {
  placeholder.Foreground=Props.Muted;search.Foreground=Props.Text;search.CaretBrush=Props.Text;System.Windows.Automation.AutomationProperties.SetName(search,"Search properties");
  var glass=new TextBlock{Text="",FontFamily=new("Segoe MDL2 Assets"),FontSize=11,Foreground=Props.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)};
  var clear=new Button{Content=new TextBlock{Text="",FontFamily=new("Segoe MDL2 Assets"),FontSize=9},Focusable=false,Padding=new(4,0,4,0),MinHeight=0,Visibility=Visibility.Collapsed,ToolTip="Clear search",Background=Brushes.Transparent,BorderThickness=new(0)};clear.Click+=(s,e)=>{search.Text="";EndSearch();};
  var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  grid.Children.Add(glass);Grid.SetColumn(placeholder,1);grid.Children.Add(placeholder);Grid.SetColumn(search,1);grid.Children.Add(search);Grid.SetColumn(clear,2);grid.Children.Add(clear);
  var box=new Border{Child=grid,Height=24,Margin=new(8,0,8,0),Padding=new(7,0,3,0),CornerRadius=new(4),Background=TimelineInk.B(0xFF151515),BorderBrush=TimelineInk.B(0xFF333333),BorderThickness=new(1),VerticalAlignment=VerticalAlignment.Center};
  search.GotKeyboardFocus+=(s,e)=>{box.BorderBrush=TimelineInk.B(0xFF0E70E0);placeholder.Visibility=Visibility.Collapsed;if(search.Text.Length>0)Search(search.Text);};
  search.LostKeyboardFocus+=(s,e)=>{box.BorderBrush=TimelineInk.B(0xFF333333);placeholder.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;};
  search.TextChanged+=(s,e)=>{clear.Visibility=search.Text.Length>0?Visibility.Visible:Visibility.Collapsed;placeholder.Visibility=search.Text.Length==0&&!search.IsKeyboardFocusWithin?Visibility.Visible:Visibility.Collapsed;Search(search.Text);};
  search.PreviewKeyDown+=(s,e)=>
  {
   if(e.Key==Key.Down&&results.Items.Count>0){results.SelectedIndex=Math.Min(results.Items.Count-1,results.SelectedIndex+1);e.Handled=true;}
   else if(e.Key==Key.Up&&results.Items.Count>0){results.SelectedIndex=Math.Max(0,results.SelectedIndex-1);e.Handled=true;}
   else if(e.Key==Key.Enter){if((results.SelectedItem??(results.Items.Count>0?results.Items[0]:null)) is SearchHit hit)Jump(hit);e.Handled=true;}
   else if(e.Key==Key.Escape){search.Text="";popup.IsOpen=false;EndSearch();e.Handled=true;}
  };
  results.ItemTemplate=(DataTemplate)XamlReader.Parse("""
  <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><StackPanel Margin="2,3,2,3"><TextBlock Text="{Binding Label}" Foreground="#E6E6E6" FontSize="12"/><TextBlock Text="{Binding Path}" Foreground="#8C8C8C" FontSize="10.5"/></StackPanel></DataTemplate>
  """);
  results.PreviewMouseLeftButtonUp+=(s,e)=>{if((e.OriginalSource as DependencyObject) is { } d&&ItemsControl.ContainerFromElement(results,d) is ListBoxItem {DataContext:SearchHit hit})Jump(hit);};
  popup.Child=new Border{Background=TimelineInk.B(0xFF202020),BorderBrush=TimelineInk.B(0xFF3A3A3A),BorderThickness=new(1),CornerRadius=new(4),Padding=new(4),Width=300,Child=results};popup.PlacementTarget=box;popup.Opened+=(s,e)=>popup.HorizontalOffset=box.ActualWidth-300;
  return box;
 }
 // Every searchable row, toggle, command and section on every page, in page order.
 internal IEnumerable<SearchHit> SearchIndex()
 {
  foreach(var (id,_,page,pageTitle) in pages)
  {
   var hits=new List<SearchHit>();void Walk(DependencyObject d,Expander[] sections)
   {
    if(d is SectionHeader)return;
    if(d is Expander e){var title=e.Header?.ToString()??"";hits.Add(new(id,pageTitle,string.Join(" › ",sections.Select(x=>x.Header?.ToString())),title,e,sections));sections=[..sections,e];}
    else if(d is FrameworkElement f&&(Props.SearchLabel(f)??(f is CheckBox or Button&&((ContentControl)f).Content is string text?text:null)) is {Length:>0} label)hits.Add(new(id,pageTitle,sections.Length>0?sections[^1].Header?.ToString()??"":"",label,f,sections));
    foreach(var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())Walk(child,sections);
   }
   Walk(page,[]);foreach(var h in hits)yield return h;
  }
 }
 internal IReadOnlyList<SearchHit> Search(string query)
 {
  var words=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);if(words.Length==0){LastResults=[];results.ItemsSource=null;popup.IsOpen=false;return LastResults;}
  static int Rank(SearchHit h,string[] w){var label=h.Label;var all=label+" "+h.Path;if(!w.All(x=>all.Contains(x,StringComparison.OrdinalIgnoreCase)))return -1;if(label.StartsWith(w[0],StringComparison.OrdinalIgnoreCase))return 0;if(w.All(x=>label.Contains(x,StringComparison.OrdinalIgnoreCase)))return 1;return 2;}
  LastResults=[..SearchIndex().Select((h,i)=>(h,i,r:Rank(h,words))).Where(t=>t.r>=0).OrderBy(t=>t.r).ThenBy(t=>t.i).Select(t=>t.h).DistinctBy(h=>(h.PageId,h.Label,h.Section)).Take(12)];
  results.ItemsSource=LastResults;results.SelectedIndex=LastResults.Count>0?0:-1;popup.IsOpen=LastResults.Count>0&&IsVisible&&!NativePlacement.Offscreen;return LastResults;// WPF would move the popup onto a visible monitor
 }
 // Shows the page, opens the sections around the hit, scrolls it into view and outlines it for a moment.
 internal void Jump(SearchHit hit)
 {
  popup.IsOpen=false;Revealing?.Invoke(hit.Target);Collapsed=false;Select(hit.PageId);foreach(var e in hit.Sections)e.IsExpanded=true;if(hit.Target is Expander own)own.IsExpanded=true;
  UpdateLayout();hit.Target.BringIntoView();UpdateLayout();
  if(scroller.IsAncestorOf(hit.Target)){var top=hit.Target.TransformToAncestor(scroller).Transform(new Point(0,0)).Y;scroller.ScrollToVerticalOffset(Math.Max(0,scroller.VerticalOffset+top-scroller.ViewportHeight*.3));UpdateLayout();}
  LastJump=hit;Dispatcher.BeginInvoke(()=>Props.Flash(hit.Target),System.Windows.Threading.DispatcherPriority.Loaded);EndSearch();
 }
 void EndSearch(){if(search.IsKeyboardFocusWithin)Focus();}
 internal bool IsInView(FrameworkElement target)
 {
  if(!target.IsVisible||!scroller.IsAncestorOf(target))return false;var top=target.TransformToAncestor(scroller).Transform(new Point(0,0)).Y;return top>=-1&&top+Math.Min(target.ActualHeight,24)<=scroller.ViewportHeight+1;
 }
 internal void RefreshHeaders(){foreach(var p in pages)Props.RefreshHeaders(p.Page);}
 internal TextBox SearchBox=>search;
 internal void FocusSearch(){Collapsed=false;search.Focus();Keyboard.Focus(search);search.SelectAll();if(search.Text.Length>0)Search(search.Text);}
 static string Glyph(string id)=>id switch{"camera"=>"\uE722","look"=>"\uE790","scene"=>"\uE706","objects"=>"\uE7B8","skins"=>"\uE771","overlays"=>"\uE81E","sound"=>"\uE767",_=>"\uE713"};
 public void Add(string id,string title,FrameworkElement page,string tip)
 {
  var name=new StackPanel{Children={new TextBlock{Text=Glyph(id),FontFamily=new("Segoe MDL2 Assets"),FontSize=17,Foreground=Props.Text,HorizontalAlignment=HorizontalAlignment.Center},new TextBlock{Text=title,FontSize=10.5,Foreground=Props.Text,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,4,0,0)}}};
  var tab=new ToggleButton{Name="PropertiesTab"+id,Content=name,Template=TabTemplate,ToolTip=tip,Focusable=false,Height=54,Cursor=Cursors.Hand};tab.Click+=(s,e)=>{if(id==selected&&!folded)Collapsed=true;else Select(id);tab.IsChecked=!folded&&id==selected;};
  System.Windows.Automation.AutomationProperties.SetName(tab,title);strip.Children.Add(tab);pages.Add((id,tab,page,title));if(selected.Length==0)Select(id);
 }
 public void Select(string id)
 {
  var page=pages.FirstOrDefault(p=>p.Id==id);if(page.Page is null)return;Collapsed=false;foreach(var p in pages)p.Tab.IsChecked=p.Id==id;if(selected==id)return;
  selected=id;pageTitle.Text=page.Title;scroller.Content=page.Page;scroller.ScrollToTop();SelectionChanged?.Invoke(id);
 }
 internal UIElement Page(string id)=>pages.First(p=>p.Id==id).Page;
}

static class StudioChrome
{
 // A slim panel header: title on the left, small icon tools on the right.
 internal static Border Header(string title,params UIElement[] tools)
 {
  var dock=new DockPanel{LastChildFill=true};var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);foreach(var t in tools)right.Children.Add(t);dock.Children.Add(right);
  dock.Children.Add(new TextBlock{Text=title,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=TimelineInk.B(0xFFE6E6E6),VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)});
  return new Border{Height=30,Background=TimelineInk.B(0xFF242424),BorderBrush=Props.Ink("Divider",0xFF0A0A0A),BorderThickness=new(0,1,0,1),Child=dock};
 }
 internal static Button Icon(string glyph,string tip,Action action,string? name=null)
 {
  var b=new Button{Content=new TextBlock{Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=12},ToolTip=tip,Focusable=false,MinHeight=24,Padding=new(6,2,6,2),Margin=new(0,0,2,0)};if(name is not null)b.Name=name;
  b.Style=Application.Current?.TryFindResource("Tool") as Style;b.Click+=(s,e)=>action();return b;
 }
}

// A part of the left panel: its header folds what is under it, and stays folded the next time the app opens. While folded the header can
// say in a few words what is inside. Whether the part applies at all (Shot or Player camera) is the window's own matter.
sealed class SidePart
{
 readonly TextBlock chevron,readout,heading;readonly Func<string>? summary;readonly string id;bool folded;
 public Border Header {get;}public Grid Body {get;}public event Action? Changed;
 public SidePart(string id,string title,UIElement content,Func<string>? summary=null,params UIElement[] tools)
 {
  this.id=id;this.summary=summary;Header=StudioChrome.Header(title,tools);Body=new Grid{Children={content}};var dock=(DockPanel)Header.Child;heading=(TextBlock)dock.Children[^1];dock.Children.Remove(heading);
  chevron=new TextBlock{FontFamily=new("Segoe MDL2 Assets"),FontSize=8,Width=14,Foreground=Props.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(9,0,0,0)};heading.Margin=new(0);
  readout=new TextBlock{FontSize=11,Foreground=Props.Muted,Margin=new(8,0,4,0),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
  var line=new DockPanel{Background=Brushes.Transparent,Cursor=Cursors.Hand,Name=id+"Fold",Children={chevron,heading,readout}};AutomationProperties.SetName(line,title);line.MouseLeftButtonDown+=(s,e)=>{e.Handled=true;Folded=!folded;};dock.Children.Add(line);
  folded=SideFolds.Is(id);Show();
 }
 public bool Folded{get=>folded;set{if(folded==value)return;folded=value;SideFolds.Set(id,value);Show();Changed?.Invoke();}}
 internal string Id=>id;internal string Readout=>readout.Text;internal string Title{get=>heading.Text;set{if(heading.Text!=value)heading.Text=value;}}
 void Show(){chevron.Text=folded?"\uE76C":"\uE70D";Body.Visibility=folded?Visibility.Collapsed:Visibility.Visible;Update();}
 // Cheap; runs with the readouts.
 internal void Update(){var text=folded&&summary is not null?summary():"";if(readout.Text!=text)readout.Text=text;}
}

// Which parts of the left panel are folded, kept beside the key bindings (so checks never touch the user's own file). A file that cannot be
// read or written only means that everything starts open.
static class SideFolds
{
 static HashSet<string>? parts;static string? from;
 static string FilePath=>Path.Combine(Keybinds.StorageFolder,"side-panel.json");
 static HashSet<string> Parts()
 {
  if(parts is not null&&from==FilePath)return parts;from=FilePath;parts=new(StringComparer.Ordinal);
  try{if(File.Exists(from))foreach(var id in JsonSerializer.Deserialize<string[]>(File.ReadAllText(from))??[])if(id is not null)parts.Add(id);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){}
  return parts;
 }
 internal static void ReadAgainForChecks()=>parts=null;
 internal static bool Is(string id)=>Parts().Contains(id);
 internal static void Set(string id,bool folded)
 {
  if(!(folded?Parts().Add(id):Parts().Remove(id)))return;
  try{Directory.CreateDirectory(Path.GetDirectoryName(from!)!);File.WriteAllText(from!,JsonSerializer.Serialize(Parts().Order(StringComparer.Ordinal)));}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
 }
}
