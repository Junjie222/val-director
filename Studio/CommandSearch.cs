using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
namespace ValorantMvm;

// "Find a command": one box over the viewport that reaches every menu command, property, player, round and campath by name.
// Up and Down pick, Enter runs, Esc closes. With nothing typed it lists what was used last.
sealed class CommandSearch:Border
{
 internal sealed record Entry(string Label,string Path,string Keys,Action Run);
 const int Shown=14,Remembered=6;static readonly List<string> recent=[];
 readonly Func<IEnumerable<Entry>> source;readonly Action closed;Entry[] entries=[];
 readonly TextBox box=new(){Name="CommandSearchBox",BorderThickness=new(0),Background=Brushes.Transparent,FontSize=14,Padding=new(2,4,2,4)};readonly ListBox list=new(){Name="CommandSearchResults",MaxHeight=420,BorderThickness=new(0),Background=Brushes.Transparent,Focusable=false};
 internal IReadOnlyList<Entry> Results=>[..list.Items.Cast<Entry>()];internal bool IsOpen=>Visibility==Visibility.Visible;
 internal CommandSearch(Func<IEnumerable<Entry>> source,Action closed)
 {
  this.source=source;this.closed=closed;Name="CommandSearch";Width=460;HorizontalAlignment=HorizontalAlignment.Center;VerticalAlignment=VerticalAlignment.Top;Margin=new(0,48,0,0);Padding=new(8);CornerRadius=new(5);Background=TimelineInk.B(0xF21C1C1C);BorderBrush=TimelineInk.B(0xFF3A3A3A);BorderThickness=new(1);Visibility=Visibility.Collapsed;Panel.SetZIndex(this,60);
  box.Foreground=Props.Text;box.CaretBrush=Props.Text;System.Windows.Automation.AutomationProperties.SetName(box,"Find a command");
  list.ItemTemplate=(DataTemplate)XamlReader.Parse("""
  <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><DockPanel Margin="2,3,2,3" LastChildFill="True"><TextBlock DockPanel.Dock="Right" Text="{Binding Keys}" Foreground="#8C8C8C" FontSize="11" VerticalAlignment="Center" Margin="8,0,0,0"/><TextBlock TextTrimming="CharacterEllipsis"><Run Text="{Binding Label,Mode=OneWay}" Foreground="#E6E6E6"/><Run Text="  "/><Run Text="{Binding Path,Mode=OneWay}" Foreground="#7C7C7C" FontSize="10.5"/></TextBlock></DockPanel></DataTemplate>
  """);
  list.HorizontalContentAlignment=HorizontalAlignment.Stretch;var stack=new StackPanel();stack.Children.Add(new Border{Child=box,Background=TimelineInk.B(0xFF121212),BorderBrush=TimelineInk.B(0xFF333333),BorderThickness=new(1),CornerRadius=new(3),Padding=new(4,0,4,0),Margin=new(0,0,0,4)});stack.Children.Add(list);Child=stack;
  box.TextChanged+=(s,e)=>Filter();list.PreviewMouseLeftButtonUp+=(s,e)=>{if(e.OriginalSource is DependencyObject d&&ItemsControl.ContainerFromElement(list,d) is ListBoxItem {DataContext:Entry hit}){e.Handled=true;Run(hit);}};
  box.PreviewKeyDown+=(s,e)=>{switch(e.Key){case Key.Down or Key.Up:Move(e.Key==Key.Down?1:-1);break;case Key.Enter:if(list.SelectedItem is Entry hit)Run(hit);break;case Key.Escape:Close();break;default:return;}e.Handled=true;};
  box.LostKeyboardFocus+=(s,e)=>{if(IsOpen&&!IsKeyboardFocusWithin&&!IsMouseOver)Close();};
 }
 internal void Open(){entries=[..source()];Visibility=Visibility.Visible;box.Text="";Filter();UpdateLayout();box.Focus();Keyboard.Focus(box);}
 internal void Close(){if(!IsOpen)return;Visibility=Visibility.Collapsed;entries=[];list.ItemsSource=null;closed();}
 internal void Type(string text)=>box.Text=text;
 internal void RunFirst(){if(list.SelectedItem is Entry hit)Run(hit);}
 void Move(int by){if(list.Items.Count==0)return;list.SelectedIndex=(list.SelectedIndex+by+list.Items.Count)%list.Items.Count;list.ScrollIntoView(list.SelectedItem);}
 void Run(Entry hit){recent.Remove(hit.Path+hit.Label);recent.Insert(0,hit.Path+hit.Label);if(recent.Count>Remembered)recent.RemoveAt(Remembered);Close();hit.Run();}
 void Filter()
 {
  var words=box.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
  list.ItemsSource=words.Length==0?[..recent.Select(r=>entries.FirstOrDefault(e=>e.Path+e.Label==r)).OfType<Entry>()]:entries.Select((e,i)=>(e,i,r:Rank(e,words))).Where(t=>t.r>=0).OrderBy(t=>t.r).ThenBy(t=>t.i).Select(t=>t.e).Take(Shown).ToArray();list.SelectedIndex=list.Items.Count>0?0:-1;
 }
 // 0: the name starts with it, 1: a word of the name does, 2: it is in the name, 3: only together with the place it is in.
 internal static int Rank(Entry e,string[] words)
 {
  bool In(string text,string w)=>text.Contains(w,StringComparison.CurrentCultureIgnoreCase);if(!words.All(w=>In(e.Label,w)||In(e.Path,w)))return -1;if(e.Label.StartsWith(string.Join(' ',words),StringComparison.CurrentCultureIgnoreCase))return 0;
  var parts=e.Label.Split([' ','(','/','-'],StringSplitOptions.RemoveEmptyEntries);return words.All(w=>parts.Any(p=>p.StartsWith(w,StringComparison.CurrentCultureIgnoreCase)))?1:words.All(w=>In(e.Label,w))?2:3;
 }
}
sealed partial class StudioWindow
{
 CommandSearch? commandSearch;internal CommandSearch? CommandSearchForChecks=>commandSearch;internal int CommandsForChecks=>Commands().Count();
 internal void FindCommand()
 {
  if(rendering||looking||flying||flyMode)return;if(progressOverlay.IsShown)progressOverlay.Hide();if(commandSearch is null){commandSearch=new(Commands,()=>{if(IsLoaded)properties.Focus();});viewport.Children.Add(commandSearch);}if(commandSearch.IsOpen)commandSearch.Close();else commandSearch.Open();
 }
 IEnumerable<CommandSearch.Entry> Commands()
 {
  // Menus that fill themselves when opened hold a disabled "(loading…)" placeholder until then; their entries are files, not commands.
  static IEnumerable<CommandSearch.Entry> Walk(MenuItem item,string path)
  {
   if(item.Header is not string name||!item.IsEnabled)yield break;var children=item.Items.OfType<MenuItem>().ToArray();
   if(children.Length==0){yield return new(name.Replace("__","_").TrimEnd('…'),path,item.InputGestureText??"",()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)));yield break;}
   if(children.Any(c=>!c.IsEnabled&&c.Header is string h&&h.StartsWith('(')))yield break;foreach(var c in children)foreach(var e in Walk(c,path.Length==0?name:path+" › "+name))yield return e;
  }
  foreach(var top in menu.Items.OfType<MenuItem>())foreach(var e in Walk(top,""))if(e.Label!=FindCommandLabel)yield return e;
  foreach(var hit in properties.SearchIndex().DistinctBy(h=>(h.PageId,h.Label,h.Section)).ToArray())yield return new(hit.Label,hit.Path,"",()=>Act(()=>{if(!propertiesShown){propertiesShown=true;FitPanels();}properties.Jump(hit);}));
  if(sandboxFeed is null)foreach(var p in match.Players)yield return new(MatchMoments.Name(match,p.Index),"Player","",()=>Act(()=>SelectPlayer(p.Index)));
  else for(var i=0;i<sandboxFeed.Actors.Count;i++){var index=i;yield return new(sandboxFeed.Name(i),"Actor","",()=>Act(()=>SelectSandboxActor(index)));}
  foreach(var r in match.Rounds)yield return new("Round "+r.Number,"Go to",TimelineInk.Clock(r.StartMs),()=>Act(()=>SeekTo(r.StartMs)));
  foreach(var shot in editor.Shots.ToArray())yield return new(shot.Name,"Camera","",()=>Act(()=>editor.Select(shot.Id)));
 }
 const string FindCommandLabel="Find a command";
}
