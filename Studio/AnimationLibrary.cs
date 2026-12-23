using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace ValorantMvm;

// The animation library: a small panel over the viewport that lists everything the selected actor can play. Choosing an entry plays it
// on the actor in the viewport until something else is chosen; Add puts it at the playhead, Replace swaps the action chosen in the
// actor's list. The preview is only drawn while the panel is open and nothing plays or renders.
sealed class AnimationLibrary:Border
{
 internal interface IHost {SceneObjectsPanel Objects {get;}bool MayPreview {get;}void Redraw();void Closed();}
 const string All="All",Favourites="Favourites",Recent="Recent";static string filter=All;static bool fitting=true;const double Pause=.35;
 internal sealed class Line:Grid
 {
  internal readonly AnimationCatalog.Entry Entry;readonly TextBlock star=new(){FontFamily=new("Segoe MDL2 Assets"),FontSize=11,Width=20,VerticalAlignment=VerticalAlignment.Center,Background=Brushes.Transparent,Cursor=Cursors.Hand};
  internal Line(AnimationCatalog.Entry e)
  {
   Entry=e;Margin=new(0,2,2,2);ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new());ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=new GridLength(38)});
   star.PreviewMouseLeftButtonDown+=(s,a)=>{AnimationShelf.Toggle(e.Id);Star();a.Handled=true;};star.ToolTip="Favourite";Star();Children.Add(star);var name=Props.Label(e.Label);SetColumn(name,1);Children.Add(name);
   var made=Props.Label(e.For is { } w?"for "+w:e.Loop?"repeats":"",true,10.5);made.Margin=new(8,0,0,0);if(e.For is not null)made.Foreground=TimelineInk.B(0xFFC9973B);SetColumn(made,2);Children.Add(made);
   var length=Props.Label($"{e.Seconds:0.0} s",true,10.5);length.HorizontalAlignment=HorizontalAlignment.Right;SetColumn(length,3);Children.Add(length);if(e.For is not null)ToolTip=$"Made for {e.For}; hands and gun may not line up.";
   System.Windows.Automation.AutomationProperties.SetName(this,e.Label);
  }
  void Star(){var on=AnimationShelf.IsFavourite(Entry.Id);star.Text=on?"\uE735":"\uE734";star.Foreground=on?TimelineInk.B(0xFFE0B040):Props.Muted;}
 }
 readonly IHost host;readonly TextBox box=new(){Name="AnimationSearch",BorderThickness=new(0),Background=Brushes.Transparent,Padding=new(2,3,2,3)};readonly ListBox list=new(){Name="AnimationList",Height=300,BorderThickness=new(1),BorderBrush=TimelineInk.B(0xFF2C2C2C),Background=TimelineInk.B(0xFF161616),Margin=new(0,4,0,6),HorizontalContentAlignment=HorizontalAlignment.Stretch};
 readonly ComboBox kind;readonly CheckBox fits;readonly ValueField length=new("AnimationLength",.1,600,.1,1,"s");readonly Button add,replace;readonly TextBlock empty=Props.Label("",true);
 readonly DispatcherTimer timer=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(33)};readonly System.Diagnostics.Stopwatch clock=new();AnimationCatalog.Entry[] entries=[];string shownFor="";bool updating;
 internal bool IsOpen=>Visibility==Visibility.Visible;internal AnimationCatalog.Entry? Chosen=>(list.SelectedItem as Line)?.Entry;internal IReadOnlyList<AnimationCatalog.Entry> Shown=>[..list.Items.OfType<Line>().Select(l=>l.Entry)];internal IReadOnlyList<AnimationCatalog.Entry> EveryEntry=>entries;
 internal AnimationLibrary(IHost host)
 {
  this.host=host;Name="AnimationLibrary";Width=336;HorizontalAlignment=HorizontalAlignment.Left;VerticalAlignment=VerticalAlignment.Top;Margin=new(12,48,0,12);Padding=new(10,6,10,8);CornerRadius=new(5);Background=TimelineInk.B(0xF21C1C1C);BorderBrush=TimelineInk.B(0xFF3A3A3A);BorderThickness=new(1);Visibility=Visibility.Collapsed;Panel.SetZIndex(this,55);
  var stack=new StackPanel();var head=new DockPanel{Margin=new(0,0,0,6)};var close=StudioChrome.Icon("\uE711","Close",Close,"AnimationLibraryClose");DockPanel.SetDock(close,Dock.Right);head.Children.Add(close);head.Children.Add(new TextBlock{Text="Animations",FontWeight=FontWeights.SemiBold,FontSize=12.5,Foreground=Props.Text,VerticalAlignment=VerticalAlignment.Center});stack.Children.Add(head);
  box.Foreground=Props.Text;box.CaretBrush=Props.Text;System.Windows.Automation.AutomationProperties.SetName(box,"Search animations");stack.Children.Add(new Border{Child=box,Background=TimelineInk.B(0xFF121212),BorderBrush=TimelineInk.B(0xFF333333),BorderThickness=new(1),CornerRadius=new(3),Padding=new(4,0,4,0),Margin=new(0,0,0,6)});
  var tools=new Grid();tools.ColumnDefinitions.Add(new());tools.ColumnDefinitions.Add(new(){Width=GridLength.Auto});kind=Props.Choice("AnimationKind",[All,Favourites,Recent,..AnimationCatalog.Kinds],i=>{if(updating)return;filter=(string)kind!.Items[i];Filter();});updating=true;kind.SelectedItem=filter;updating=false;tools.Children.Add(kind);
  fits=new CheckBox{Name="AnimationFits",Content="Fits weapon",IsChecked=fitting,Focusable=false,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center,ToolTip="Hide animations made for other weapons and agents."};fits.Click+=(s,e)=>{fitting=fits.IsChecked==true;Filter();};Grid.SetColumn(fits,1);tools.Children.Add(fits);stack.Children.Add(tools);
  var results=new Grid();results.Children.Add(list);empty.HorizontalAlignment=HorizontalAlignment.Center;results.Children.Add(empty);stack.Children.Add(results);VirtualizingPanel.SetIsVirtualizing(list,true);ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
  Props.DialogRow(stack,"Length",length,"How long it lasts. Idles repeat, collecting and removing repeat their middle, and the others hold their last frame.");length.ValueChanged+=v=>clock.Restart();
  add=Props.Command("Add at playhead","AnimationAdd",()=>Put(false));replace=Props.Command("Replace chosen","AnimationReplace",()=>Put(true),"Put it in place of the action chosen in the actor's list, at the same time.");Props.Buttons(stack,add,replace);Child=stack;
  box.TextChanged+=(s,e)=>Filter();list.SelectionChanged+=(s,e)=>{if(!updating)Choose();};list.MouseDoubleClick+=(s,e)=>{if(e.OriginalSource is DependencyObject d&&ItemsControl.ContainerFromElement(list,d) is ListBoxItem)Put(false);};
  box.PreviewKeyDown+=(s,e)=>{if(e.Key is Key.Down or Key.Up&&list.Items.Count>0){list.SelectedIndex=Math.Clamp(list.SelectedIndex+(e.Key==Key.Down?1:-1),0,list.Items.Count-1);list.ScrollIntoView(list.SelectedItem);}else if(e.Key==Key.Enter)Put(false);else return;e.Handled=true;};
  PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){Close();e.Handled=true;}};timer.Tick+=(s,e)=>Tick();Unloaded+=(s,e)=>{timer.Stop();SceneActors.Preview=null;};
 }
 internal void Open(){Visibility=Visibility.Visible;Sync();if(host.Objects.ActorChosenAction is { } a&&list.Items.OfType<Line>().FirstOrDefault(l=>l.Entry.Action==a.Kind&&l.Entry.Clip==a.Clip) is { } line){list.SelectedItem=line;list.ScrollIntoView(line);if(a.EndMs is { } end)length.SetValue((end-a.TimeMs)/1000d);}box.Focus();Keyboard.Focus(box);}
 internal void Close(){if(!IsOpen)return;Visibility=Visibility.Collapsed;Stop();host.Closed();}
 // The panel follows the selected actor: another agent or weapon is another list, and without an actor there is nothing to show.
 internal void Sync()
 {
  if(!IsOpen)return;if(host.Objects.Selected is not {Kind:"actor",Actor:{ } a} o||RecordedPlayers.Available is false){Close();return;}var held=a.EquippedAt(host.Objects.Now);var key=held.Agent+":"+held.Weapon;
  if(key!=shownFor){shownFor=key;entries=RecordedPlayers.LoadBundled().ActorLibrary(held.Agent,held.Weapon);Filter();}replace.IsEnabled=host.Objects.ActorChosenAction is not null;if(SceneActors.Preview is { } p&&p.Id!=o.Id)clock.Restart();
 }
 internal void Search(string text)=>box.Text=text;internal void Pick(AnimationCatalog.Entry e){list.SelectedItem=list.Items.OfType<Line>().First(l=>l.Entry==e);}internal void SetLength(double seconds)=>length.SetValue(seconds);internal bool ShowFitting{set{fitting=value;fits.IsChecked=value;Filter();}}
 void Filter()
 {
  var was=Chosen?.Id;var words=box.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);IEnumerable<AnimationCatalog.Entry> show=entries;if(fitting)show=show.Where(e=>e.Fits);
  if(filter==Favourites)show=show.Where(e=>AnimationShelf.IsFavourite(e.Id));else if(filter==Recent)show=AnimationShelf.Recent.Select(id=>show.FirstOrDefault(e=>e.Id==id)).OfType<AnimationCatalog.Entry>().ToArray();else if(filter!=All)show=show.Where(e=>e.Kind==filter);
  if(words.Length>0)show=show.Where(e=>words.All(w=>(e.Label+" "+e.Kind+" "+e.For).Contains(w,StringComparison.CurrentCultureIgnoreCase)));
  updating=true;try{var lines=show.Select(e=>new Line(e)).ToArray();list.ItemsSource=lines;list.SelectedItem=lines.FirstOrDefault(l=>l.Entry.Id==was);empty.Text=lines.Length>0?"":filter==Favourites&&words.Length==0?"Star an animation to keep it here.":filter==Recent&&words.Length==0?"Nothing used yet.":"No match.";}finally{updating=false;}
  if(Chosen?.Id!=was)Choose();else Enable();
 }
 void Enable(){add.IsEnabled=Chosen is not null;replace.IsEnabled=Chosen is not null&&host.Objects.ActorChosenAction is not null;length.IsEnabled=Chosen?.Stretches==true;}
 void Choose()
 {Enable();if(Chosen is not { } e){Stop();return;}length.SetValue(Math.Clamp(e.Loop&&e.Seconds<8?e.Seconds*Math.Max(1,Math.Round(4/e.Seconds)):e.Seconds,.1,600));clock.Restart();timer.Start();Tick();}
 // Shows a moment of the chosen animation now and holds it there (a still capture has no clock to wait for).
 internal void ShowAt(double seconds){timer.Stop();clock.Reset();Show(seconds);}
 void Tick(){if(Chosen is not { } e||!IsOpen){Stop();return;}Show(clock.Elapsed.TotalSeconds%(Total(e)+Pause));}
 double Total(AnimationCatalog.Entry e)=>e.Stretches?length.Value:e.Seconds;
 void Show(double seconds)
 {
  if(!host.MayPreview||Chosen is not { } e||host.Objects.Selected is not {Kind:"actor"} o){if(SceneActors.Preview is not null){SceneActors.Preview=null;host.Redraw();}return;}
  SceneActors.Preview=new(o.Id,e.Action,e.Clip,seconds,Total(e));host.Redraw();
 }
 void Stop(){timer.Stop();if(SceneActors.Preview is null)return;SceneActors.Preview=null;host.Redraw();}
 // Rendering and playback show the project, never the preview.
 internal void Suspend(){if(SceneActors.Preview is not null){SceneActors.Preview=null;host.Redraw();}}
 internal void Put(bool instead)
 {if(Chosen is not { } e||instead&&host.Objects.ActorChosenAction is null)return;if(host.Objects.ActorPerform(e,Total(e),instead?host.Objects.ActorChosenAction:null)){AnimationShelf.Used(e.Id);Enable();}}
}
sealed partial class StudioWindow:AnimationLibrary.IHost
{
 AnimationLibrary? animations;internal AnimationLibrary? AnimationsForChecks=>animations;
 SceneObjectsPanel AnimationLibrary.IHost.Objects=>objectPanel!;bool AnimationLibrary.IHost.MayPreview=>!rendering&&!playing;void AnimationLibrary.IHost.Redraw()=>gpu.Invalidate();void AnimationLibrary.IHost.Closed(){if(IsLoaded)properties.Focus();}
 // Opens for the selected actor, or for the first one in the scene when something else is selected.
 internal void OpenAnimations()
 {
  if(rendering||looking||flying||flyMode||objectPanel is null)return;if(objectPanel.Selected is not {Kind:"actor"})
  {if(RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Kind=="actor"&&!o.Hidden) is not { } first){status.Text="Add an actor first (Scene › Add actor).";return;}objectPanel.Select(first.Id);}
  if(animations is null){animations=new(this);viewport.Children.Add(animations);}if(animations.IsOpen)animations.Close();else animations.Open();
 }
}
