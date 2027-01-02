using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.LoaderTheme;
namespace ValorantMvm;

// The start screen's Projects and Demos: one list each, with the chosen line's details and actions on the right.
sealed partial class LoaderWindow
{
 sealed record Column<T>(string Title,double Width,Func<T,string> Text,Func<T,IComparable> Order,Func<T,Brush>? Ink=null,bool MostFirst=false,Func<T,string?>? Note=null,Func<T,Brush?>? Dot=null);
 // Headings sort, a click chooses, a double-click opens. Lines keep the number they have in the unsorted list as their control name.
 sealed class Table<T>(LoaderWindow owner,string id,Func<T,string> key,Action<T> open,Column<T>[] columns) where T:class
 {
  readonly List<(T Item,Pressable Row,Action Mark,Action Refresh)> shown=[];
  TextBlock[] arrows=[];StackPanel rows=new();IReadOnlyList<T> items=[];Func<FrameworkElement>? blank;int sort=-1;bool down;string? chosen;
  internal Func<T,bool> Match=_=>true;internal Action? Changed;
  internal int Shown=>shown.Count;internal bool Focused=>shown.Any(s=>s.Row.IsKeyboardFocused);
  internal T? Chosen=>shown.FirstOrDefault(s=>key(s.Item)==chosen).Item;
  Grid Cells(){var grid=new Grid();foreach(var c in columns)grid.ColumnDefinitions.Add(new(){Width=new(c.Width,GridUnitType.Star)});return grid;}
  internal FrameworkElement Build()
  {
   rows=new();shown.Clear();arrows=new TextBlock[columns.Length];var head=Cells();
   for(var i=0;i<columns.Length;i++)
   {
    var at=i;var text=owner.Txt(columns[i].Title,11.5,MutedB);var arrow=arrows[i]=owner.Glyph("",8,MutedB);arrow.Margin=new(6,2,0,0);text.VerticalAlignment=VerticalAlignment.Center;
    var cell=new Pressable{Child=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(12,0,12,0),Children={text,arrow}}};cell.Restyle=s=>text.Foreground=arrow.Foreground=s.Hot||s.IsKeyboardFocused?TextB:MutedB;
    cell.Click+=()=>SortBy(at);Grid.SetColumn(cell,i);head.Children.Add(owner.Reg(cell,$"{id}-sort-{i}"));
   }
   Arrows();var bar=new Border{Height=29,Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=head};DockPanel.SetDock(bar,Dock.Top);
   var scroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
   // The headings stay over their columns when a scroll bar takes its share of the width.
   scroll.ScrollChanged+=(_,_)=>head.Margin=new(0,0,scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible?8:0,0);
   return new DockPanel{Children={bar,scroll}};
  }
  void Arrows(){for(var i=0;i<arrows.Length;i++)arrows[i].Text=i!=sort?"":down?"\uE70D":"\uE70E";}
  void SortBy(int at){down=sort==at?!down:columns[at].MostFirst;sort=at;Arrows();if(blank is not null)Show(items,blank);}
  internal void Show(IReadOnlyList<T> list,Func<FrameworkElement> empty)
  {
   var focused=Focused;for(var i=0;i<items.Count;i++)owner.named.Remove($"{id}-{i}");
   items=list;blank=empty;rows.Children.Clear();shown.Clear();
   var picked=items.Select((item,index)=>(Item:item,Index:index)).Where(p=>Match(p.Item));if(sort>=0){var by=columns[sort].Order;picked=down?picked.OrderByDescending(p=>by(p.Item)):picked.OrderBy(p=>by(p.Item));}
   foreach(var (item,index) in picked.ToArray())rows.Children.Add(Line(item,index));
   if(shown.Count==0)rows.Children.Add(new Border{Padding=new(12,10,12,0),Child=items.Count==0?empty():owner.Empty("Nothing found","No line in this list contains that text.")});
   else if(Chosen is null)chosen=key(shown[0].Item);
   foreach(var s in shown)s.Mark();if(focused)shown.FirstOrDefault(s=>key(s.Item)==chosen).Row?.Focus();Changed?.Invoke();
  }
  Pressable Line(T item,int index)
  {
   var cells=Cells();var bg=Live(Header,0);var texts=new List<(TextBlock Text,Func<Brush> Ink,Column<T> Column,System.Windows.Shapes.Ellipse? Dot)>();
   for(var i=0;i<columns.Length;i++)
   {
    var c=columns[i];Func<Brush> ink=()=>c.Ink?.Invoke(item)??TextB;var text=owner.Txt(c.Text(item),12,ink());text.VerticalAlignment=VerticalAlignment.Center;
    System.Windows.Shapes.Ellipse? dot=null;FrameworkElement cell=text;
    if(c.Dot?.Invoke(item) is { } dotInk)
    {
     dot=new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=dotInk,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,1,7,0)};
     cell=new StackPanel{Orientation=Orientation.Horizontal,Children={dot,text}};
    }
    texts.Add((text,ink,c,dot));
    if(c.Note?.Invoke(item) is { } note){var more=owner.Txt(note,11.5,AmberB);more.VerticalAlignment=VerticalAlignment.Center;more.Margin=new(8,0,0,0);DockPanel.SetDock(more,Dock.Right);cell=new DockPanel{HorizontalAlignment=HorizontalAlignment.Left,Children={more,cell}};}
    cell.Margin=new(12,0,12,0);Grid.SetColumn(cell,i);cells.Children.Add(cell);
   }
   var row=new Pressable{Height=32,Background=bg,BorderBrush=RowLineB,BorderThickness=new(0,0,0,1),Child=cells,Cursor=Cursors.Arrow};
   void Mark()
   {
    var on=key(item)==chosen;bg.Color=on?Rgb(Picked):row.Hot||row.IsKeyboardFocused?Rgb(Header):Rgb(Header,0);
    texts[0].Text.FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;
    foreach(var (text,ink,_,dot) in texts){var brush=ink();text.Foreground=on?TextB:brush;if(dot is not null)dot.Fill=brush;}
   }
   void Refresh()
   {
    var on=key(item)==chosen;
    foreach(var (text,ink,c,dot) in texts)
    {
     var next=c.Text(item);if(text.Text!=next)text.Text=next;
     var brush=ink();text.Foreground=on?TextB:brush;if(dot is not null)dot.Fill=c.Dot?.Invoke(item)??brush;
    }
   }
   row.Restyle=_=>Mark();row.Click+=()=>Choose(item);row.DoubleClick+=()=>{Choose(item);open(item);};shown.Add((item,row,Mark,Refresh));return owner.Reg(row,$"{id}-{index}");
  }
  internal void RefreshCells(){foreach(var s in shown)s.Refresh();}
  internal void Choose(T item){chosen=key(item);foreach(var s in shown)s.Mark();Changed?.Invoke();}
  internal void Move(int step)
  {
   if(shown.Count==0)return;var at=shown.FindIndex(s=>key(s.Item)==chosen);var next=shown[Math.Clamp(at+step,0,shown.Count-1)];var focus=Focused;
   Choose(next.Item);next.Row.BringIntoView();if(focus)next.Row.Focus();
  }
  internal void OpenChosen(){if(Chosen is { } item)open(item);}
 }
 static readonly SolidColorBrush RowLineB=Solid(0x1F1F1F);const uint Picked=0x1C4A82;
 Table<RecentProject>? projectTable;Table<DemoInfo>? demoTable;string homeTab="projects",homeSearch="";Action<bool>? tabButtons;
 FrameworkElement? projectView,demoView;StackPanel? homePanel;TextBox? homeSearchBox;TextBlock? homeCount;Pressable? readAllButton,queuePauseButton,showHiddenButton;string? transientStatus;DateTime transientStatusUntil;int transientStatusVersion;(string Key,FrameworkElement View)? homePicture,mapPicture;object? homeToken;bool recentsRead;
 Table<RecentProject> ProjectTable=>projectTable??=new(this,"recent",p=>p.Path,p=>_=OpenProjectAsync(p.Path),
 [
  new("Name",2.06,p=>p.Name,p=>p.Name,Note:p=>p.IsRecovery?"Recovered copy":null),
  new("Map",1,p=>MapOf(DemoOf(p)),p=>MapOf(DemoOf(p))),
  new("Cameras",1,p=>p.Campaths.ToString(CultureInfo.InvariantCulture),p=>p.Campaths,MostFirst:true),
  new("Match length",1,p=>LengthOf(DemoOf(p)),p=>LengthOrder(DemoOf(p)),MostFirst:true),
  new("Edited",1,p=>Ago(p.ModifiedUtc),p=>p.ModifiedUtc,MostFirst:true)
 ]);
 internal void PickDemo(DemoInfo? demo){if(demo is not null)DemoTable.Choose(demo);}
 Table<DemoInfo> DemoTable=>demoTable??=new(this,"demo",d=>d.Path,d=>{if(d.CanStart)StartFrom(d);else if(d.NeedsRead)StartReadingDemo(d);else if(d is {Supported:true,Prepared:false} or {PreparationState:ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets})PrepareMatch(d);},
 [
  new("Map",1.1,MapOf,MapOf),
  new("Match length",1,LengthOf,d=>LengthOrder(d),MostFirst:true),
  new("Rounds",0.8,d=>FactOf(d,"Rounds")??"–",d=>int.TryParse(FactOf(d,"Rounds"),out var n)?n:-1,MostFirst:true),
  new("File",2,d=>AutomaticReplayImport.FileName(d.Path),d=>AutomaticReplayImport.FileName(d.Path),_=>MutedB),
  new("Status",1.45,StatusCell,d=>StatusRank(d),StatusInk,Dot:StatusInk)
 ]);
 DemoInfo? DemoOf(RecentProject p)=>demos.FirstOrDefault(d=>Same(d.Path,p.DemoPath));
 static string? FactOf(DemoInfo? demo,string label)=>demo?.Facts.Where(f=>f.Label==label).Select(f=>f.Value).FirstOrDefault();
 static string MapOf(DemoInfo? demo)=>demo is null?"–":demo.Map??FactOf(demo,"Map")??(demo.PreparationState==ReplayPreparationState.NeedsMapAssets?Needs(demo).Map?.Name:null)??"–";
 static string LengthOf(DemoInfo? demo)=>FactOf(demo,"Length")??(demo?.DurationMs>0?Clock(demo.DurationMs/1000d):"–");
 static int LengthOrder(DemoInfo? demo)=>LengthOf(demo).Split(':') is [var m,var s]&&int.TryParse(m,out var minutes)&&int.TryParse(s,out var seconds)?minutes*60+seconds:-1;
 static string StatusOf(DemoInfo demo)=>demo.IsChecking?"Checking":demo.Supported?demo.Prepared switch{true=>"Ready",false=>"Not prepared",_=>"Checking"}:demo.NeedsTools?"Replay tools missing":demo.NeedsRead?"Not read yet":demo.PreparationState is { } state?(state==ReplayPreparationState.Ready?"Finishing":AutomaticReplayImport.Badge(state)):demo.NeedsAssets?"Needs setup":"Not supported yet";
 static string StatusCell(DemoInfo demo)
 {
  if(!demo.Supported&&demo.PreparationState is ReplayPreparationState.Preparing or ReplayPreparationState.Queued&&AutomaticReplayImport.Estimate(demo.Path) is { } e)
   return e.Active?$"Preparing {Math.Floor(e.Done*100+1e-6):0}%":e.Position>0?$"Queued #{e.Position}":"Queued";
  return StatusOf(demo);
 }
 static int StatusRank(DemoInfo demo)=>demo.CanStart?0:demo.PreparationState is ReplayPreparationState.Preparing or ReplayPreparationState.Ready&&!demo.IsChecking?1:demo.Supported&&demo.Prepared==false?2:demo.NeedsAssets||demo.PreparationState is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets?3:demo.PreparationState==ReplayPreparationState.WaitingForResources?4:demo.PreparationState==ReplayPreparationState.Queued&&!demo.IsChecking?5:demo.IsChecking||demo.Prepared is null||demo.PreparationState==ReplayPreparationState.WaitingForFile?6:demo.NeedsRead?7:demo.NeedsTools?8:demo.PreparationState==ReplayPreparationState.Cancelled?9:10;
 static Brush StatusInk(DemoInfo demo)=>demo.CanStart?ReadyB
  :demo.PreparationState==ReplayPreparationState.Preparing&&!demo.IsChecking?AccentTextB
  :demo.NeedsTools||demo.NeedsAssets||(demo.Supported&&demo.Prepared==false)||demo.PreparationState is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets or ReplayPreparationState.WaitingForResources?AmberB
  :demo.IsChecking||(demo.Supported&&demo.Prepared is null)||demo.PreparationState is ReplayPreparationState.Queued or ReplayPreparationState.WaitingForFile or ReplayPreparationState.Ready?QueueB
  :demo.NeedsRead?MutedB
  :demo.PreparationState==ReplayPreparationState.Cancelled?DimB
  :DangerB;
 bool Found(params string?[] texts)=>homeSearch.Length==0||texts.Any(t=>t?.Contains(homeSearch,StringComparison.CurrentCultureIgnoreCase)==true);
 internal string HomeTab=>homeTab;
 internal void ShowTab(string tab)
 {
  if(busy)return;homeTab=tab;if(PageName!="home"){GoHome();return;}
  if(homeSearchBox is { } box)box.Text="";ApplyTab();
 }
 void ApplyTab()
 {
  MarkTabs();if(projectView is null||demoView is null||homePanel is null)return;tabButtons?.Invoke(homeTab=="demos");var (view,other)=homeTab=="demos"?(demoView,projectView):(projectView,demoView);var change=view.Visibility!=Visibility.Visible;
  other.Visibility=Visibility.Collapsed;view.Visibility=Visibility.Visible;FillPanel();if(!change)return;var from=homeTab=="demos"?PageShift:-PageShift;Motion.Enter(view,from);Motion.Enter(homePanel,from);
 }
 FrameworkElement BuildHome()
 {
  named.Clear();homeSearch="";homePicture=mapPicture=null;transientStatus=null;
  var root=new Grid{Background=ContentB};root.ColumnDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new(320)});
  var main=new Grid();foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),new GridLength(28)})main.RowDefinitions.Add(new(){Height=height});root.Children.Add(main);
  noticeHost=new Border();main.Children.Add(new ScrollViewer{Content=noticeHost,MaxHeight=260,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});NoticesLoading=FillNoticesAsync(noticeHost);
  var tools=new DockPanel{Margin=new(12,9,12,9)};homeSearchBox=Reg(new TextBox{Style=textBox,Padding=new(29,0,8,0),ToolTip="Ctrl+F"},"search");
  var icon=Glyph("\uE721",12,MutedB);icon.Margin=new(10,0,0,0);icon.IsHitTestVisible=false;icon.HorizontalAlignment=HorizontalAlignment.Left;var word=At(Txt("Search",12,DimB),32,0);word.VerticalAlignment=VerticalAlignment.Center;word.IsHitTestVisible=false;
  homeSearchBox.TextChanged+=(_,_)=>{homeSearch=homeSearchBox.Text.Trim();word.Visibility=homeSearchBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;FillDemos();};
  var search=new Grid{Width=220,Children={homeSearchBox,icon,word}};DockPanel.SetDock(search,Dock.Right);tools.Children.Add(search);
  var create=Primary("New project","new-project");create.ToolTip="Ctrl+N. Needs a match that is prepared.";ToolTipService.SetShowOnDisabled(create,true);create.Click+=()=>ShowNewProject(homeTab=="demos"&&DemoTable.Chosen is {CanStart:true} demo?demo:null);createButton=create;
  var open=Secondary("Open project",null,"open-project");open.ToolTip="Ctrl+O";open.Click+=()=>OpenProject(null);
  var browse=Secondary("Browse demo",null,"browse-demo");browse.ToolTip="Add a .vrf file from another folder";browse.Click+=BrowseDemo;
  var readAll=Secondary("Read all",null,"read-all");readAll.ToolTip="Queue all unread replays (newest first)";readAll.Visibility=Visibility.Collapsed;readAll.Click+=ReadAllUnreadDemos;readAllButton=readAll;
  var queuePause=Secondary("Pause queue",null,"queue-pause");queuePause.Visibility=Visibility.Collapsed;queuePause.Click+=()=>{AutomaticReplayImport.SetUserPaused(!AutomaticReplayImport.UserPaused);UpdateQueuePauseButton();UpdateDemoCount();};queuePauseButton=queuePause;
  var showHidden=Secondary("Show hidden",null,"show-hidden");showHidden.Visibility=Visibility.Collapsed;showHidden.ToolTip="Restore demos you hid from this list";showHidden.Click+=()=>{HiddenDemos.UnhideAll();RefreshDemoList();ShowTransientStatus("Restored hidden demos.");};showHiddenButton=showHidden;
  var buttons=new StackPanel{Orientation=Orientation.Horizontal};foreach(var button in new[]{create,open,browse,readAll,queuePause,showHidden}){button.Margin=new(0,0,8,0);buttons.Children.Add(button);}tools.Children.Add(buttons);
  // Each tab shows only its own buttons; a match offers New project beside its details.
  tabButtons=demoTab=>{create.Visibility=open.Visibility=demoTab?Visibility.Collapsed:Visibility.Visible;browse.Visibility=demoTab?Visibility.Visible:Visibility.Collapsed;UpdateDemoToolbarButtons();};
  var bar=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,0,0,1),Child=tools};Grid.SetRow(bar,1);main.Children.Add(bar);
  ProjectTable.Match=p=>Found(p.Name,MapOf(DemoOf(p)));DemoTable.Match=d=>Found(d.Title,MapOf(d),AutomaticReplayImport.FileName(d.Path),StatusOf(d));
  ProjectTable.Changed=()=>{if(homeTab!="demos")FillPanel();};DemoTable.Changed=()=>{if(homeTab=="demos")FillPanel();};
  projectView=ProjectTable.Build();demoView=DemoTable.Build();(homeTab=="demos"?projectView:demoView).Visibility=Visibility.Collapsed;var lists=new Grid{Children={projectView,demoView}};Grid.SetRow(lists,2);main.Children.Add(lists);
  var queueTick=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(1)};
  queueTick.Tick+=(_,_)=>{if(homeTab!="demos")return;UpdateDemoToolbarButtons();if(AutomaticReplayImport.QueueSummary() is null&&!AutomaticReplayImport.UserPaused)return;DemoTable.RefreshCells();UpdateDemoCount();};
  root.Loaded+=(_,_)=>queueTick.Start();root.Unloaded+=(_,_)=>queueTick.Stop();
  homeCount=Txt("",11.5,DimB);var version=Txt("Version "+AppVersion.Text,11.5,DimB);homeCount.VerticalAlignment=version.VerticalAlignment=VerticalAlignment.Center;version.Margin=new(12,0,0,0);DockPanel.SetDock(version,Dock.Right);
  var foot=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(0,1,0,0),Child=new DockPanel{Margin=new(12,0,12,0),Children={version,homeCount}}};Grid.SetRow(foot,3);main.Children.Add(foot);
  homePanel=new StackPanel();var side=new Border{Background=InkB,BorderBrush=DividerB,BorderThickness=new(1,0,0,0),Child=new ScrollViewer{Content=homePanel,Padding=new(12),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false}};Grid.SetColumn(side,1);root.Children.Add(side);
  RecentShown=[];recentsRead=false;homeToken=root;FillDemos();ApplyTab();LoadRecents(root);return root;
 }
 void UpdateDemoToolbarButtons()
 {
  if(readAllButton is { } readAll)
   readAll.Visibility=homeTab=="demos"&&AutomaticReplayImport.Running&&demos.Any(d=>d.NeedsRead)?Visibility.Visible:Visibility.Collapsed;
  if(showHiddenButton is { } hiddenBtn)
  {
   var show=homeTab=="demos"&&hiddenDemoCount>0;
   hiddenBtn.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   if(show&&hiddenBtn.Child is Panel panel&&panel.Children.OfType<TextBlock>().LastOrDefault() is { } label)
    label.Text=$"Show hidden ({hiddenDemoCount})";
  }
  UpdateQueuePauseButton();
 }
 void UpdateQueuePauseButton()
 {
  if(queuePauseButton is not { } button)return;
  var paused=AutomaticReplayImport.UserPaused;
  var show=homeTab=="demos"&&(AutomaticReplayImport.QueueSummary() is not null||paused);
  button.Visibility=show?Visibility.Visible:Visibility.Collapsed;
  if(!show)return;
  if(button.Child is Panel panel&&panel.Children.OfType<TextBlock>().LastOrDefault() is { } label)label.Text=paused?"Resume queue":"Pause queue";
  button.ToolTip=paused?"Resume reading queued replays":"Pause replay reading queue";
 }
 void StartReadingDemo(DemoInfo demo)
 {
  AutomaticReplayImport.Read(demo.Path);
  if(discovery is { } worker)_=worker.ScanOnceAsync();
  RefreshDemoList();
 }
 void ReadAllUnreadDemos()
 {
  var unread=demos.Where(d=>d.NeedsRead).Select(d=>d.Path).ToArray();
  if(unread.Length==0)return;
  AutomaticReplayImport.ReadBatch(unread);
  if(discovery is { } worker)_=worker.ScanOnceAsync();
  RefreshDemoList();
 }
 string DemoCount()=>DemoInfo.Count(demos);
 void FillDemos()
 {
  if(homePanel is null)return;named.Remove("demos-empty-browse");DemoTable.Show(demos,EmptyDemos);UpdateDemoToolbarButtons();
  FillProjects();
 }
 FrameworkElement EmptyDemos()
 {
  var stack=(StackPanel)Empty("No demos yet","In VALORANT, go to Career → Match History → Download Replay and the match will appear here automatically. You can also browse for any .vrf replay file on this PC.");
  var browse=Secondary("Browse demo",null,"demos-empty-browse");browse.HorizontalAlignment=HorizontalAlignment.Left;browse.Margin=new(0,12,0,0);browse.Click+=BrowseDemo;
  stack.Children.Add(browse);return stack;
 }
 // With a match chosen, New project is about that match; it never starts with another one instead.
 bool CanCreate=>homeTab=="demos"&&DemoTable.Chosen is { } chosen?chosen.CanStart:demos.Any(d=>d.CanStart);
 // A project's map and length come from its demo, so its line is written again when the demos change.
 void FillProjects(){named.Remove("projects-go-demos");ProjectTable.Show(RecentShown,EmptyProjects);}
 FrameworkElement EmptyProjects()
 {
  if(!recentsRead)return new Border();
  var stack=(StackPanel)Empty("No projects yet","Prepare a match under Demos, then press New project. Your Valorant Director projects will appear here.");
  var go=Primary("Open Demos","projects-go-demos");go.HorizontalAlignment=HorizontalAlignment.Left;go.Margin=new(0,12,0,0);go.Click+=()=>ShowTab("demos");
  stack.Children.Add(go);return stack;
 }
 void FillPanel()
 {
  if(homePanel is not { } panel)return;panel.Children.Clear();foreach(var key in named.Keys.Where(k=>k.StartsWith("chosen-",StringComparison.Ordinal)).ToArray())named.Remove(key);
  if(homeTab=="demos")DemoDetails(panel);else ProjectDetails(panel);if(createButton is not null)createButton.IsEnabled=CanCreate;
  if(homeCount is null)return;
  if(homeTab=="demos")UpdateDemoCount();else UpdateProjectCount();
 }
 void UpdateProjectCount()
 {
  if(homeCount is null||homeTab=="demos")return;
  if(ShowActiveTransientStatus())return;
  var total=RecentShown.Count;
  homeCount.Foreground=DimB;homeCount.Text=homeSearch.Length>0?$"{ProjectTable.Shown} of {total} projects":total==0?"":total==1?"1 project":$"{total} projects";
 }
 void UpdateDemoCount()
 {
  if(homeCount is null||homeTab!="demos")return;
  if(ShowActiveTransientStatus())return;
  var left=AutomaticReplayImport.UserPaused?"Queue paused":AutomaticReplayImport.QueueSummary() is { } q&&q.TotalLeft>TimeSpan.Zero?Approx(q.TotalLeft)+" left":null;
  homeCount.Foreground=DimB;homeCount.Text=string.Join("  ·  ",new[]{DemoCount(),left,discoveryStatus}.Where(t=>!string.IsNullOrEmpty(t)));
 }
 bool ShowActiveTransientStatus()
 {
  if(transientStatus is null||DateTime.UtcNow>=transientStatusUntil){transientStatus=null;return false;}
  if(homeCount is not null){homeCount.Text=transientStatus;homeCount.Foreground=AmberB;}
  return true;
 }
 void ShowTransientStatus(string text,int seconds=5)
 {
  var version=++transientStatusVersion;
  transientStatus=text;transientStatusUntil=DateTime.UtcNow.AddSeconds(seconds);
  if(homeCount is not null){homeCount.Text=text;homeCount.Foreground=AmberB;}
  var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(seconds)};
  timer.Tick+=(_,_)=>{timer.Stop();if(closed||transientStatusVersion!=version)return;transientStatus=null;if(PageName=="home"){if(homeTab=="demos")UpdateDemoCount();else UpdateProjectCount();}};
  timer.Start();
 }
 void Facts(StackPanel panel,IEnumerable<(string Label,string Value,Brush Ink)> facts,Brush? statusDot=null)
 {
  foreach(var (label,value,ink) in facts)
  {
   var name=Txt(label,12,MutedB);var text=Txt(value,12,ink);name.VerticalAlignment=text.VerticalAlignment=VerticalAlignment.Center;name.Margin=new(0,0,12,0);
   FrameworkElement right=text;
   if(statusDot is not null&&label=="Status")
   {
    var dot=new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=statusDot,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,1,6,0)};
    right=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={dot,text}};
   }
   else text.HorizontalAlignment=HorizontalAlignment.Right;
   panel.Children.Add(new Border{Height=28,BorderBrush=LineB,BorderThickness=new(0,1,0,0),Child=new DockPanel{Children={name,right}}});
  }
  panel.Children.Add(new Border{Height=1,Background=LineB});
 }
 Pressable Wide(Pressable button,double top,Action click){((FrameworkElement)button.Child).HorizontalAlignment=HorizontalAlignment.Center;button.Margin=new(0,top,0,0);button.Click+=click;return button;}
 AspectBox Picture(string note,params string?[] paths)=>new(16/9.0){Child=Thumbnail(note,paths),Margin=new(0,0,0,11)};
 // The map this match was played on. The same view is used again while only the match's details change.
 FrameworkElement MapPicture(DemoInfo demo)
 {
  var map=MapOf(demo);if(map=="–")map="";if(mapPicture is { } kept&&kept.Key==map){(VisualTreeHelper.GetParent(kept.View) as Panel)?.Children.Remove(kept.View);return kept.View;}
  var view=Picture(map.Length==0?"The map is not known yet":map+"\nIts picture appears once a match on it has been opened",MapPictures.PathOf(map));mapPicture=(map,view);return view;
 }
 void ProjectDetails(StackPanel panel)
 {
  if(ProjectTable.Chosen is not { } project){if(RecentShown.Count>0)panel.Children.Add(Txt("No project selected",12,MutedB));return;}
  var map=MapPictures.PathOf(MapOf(DemoOf(project)));var picture=project.ThumbnailPath+"|"+project.ModifiedUtc.UtcTicks+"|"+map;if(homePicture?.Key!=picture)homePicture=(picture,Picture("The picture appears after the first save",project.ThumbnailPath,map));
  panel.Children.Add(homePicture!.Value.View);panel.Children.Add(Txt(project.Name,13,TextB,FontWeights.SemiBold));
  // A recovery copy (written when a save failed) is opened like any project, but must never pass for the original.
  if(project.IsRecovery)panel.Children.Add(At(Txt("Recovered copy. The original file is kept as it was.",12,AmberB,null,double.PositiveInfinity,true),0,2));
  panel.Children.Add(new Border{Height=9});var demo=DemoOf(project);
  var match=OpenableFiles.Kind(project.DemoPath)==OpenableKind.Take?("Recording",TextB):demo is null?("Not in Demos",MutedB):(StatusOf(demo),StatusInk(demo));
  Facts(panel,[("Map",MapOf(demo),TextB),("Match length",LengthOf(demo),TextB),("Cameras",project.Campaths.ToString(CultureInfo.InvariantCulture),TextB),("Edited",Ago(project.ModifiedUtc),TextB),("Match",match.Item1,match.Item2)]);
  panel.Children.Add(Wide(Primary("Open","chosen-open"),12,()=>_=OpenProjectAsync(project.Path)));
  panel.Children.Add(Wide(Secondary("Open file location",null,"chosen-location"),8,()=>_=RevealAsync(project.Path)));
  var remove=Wide(Secondary("Remove from list",null,"chosen-remove"),8,()=>RemoveRecent(project));remove.ToolTip="The project file stays on this PC";panel.Children.Add(remove);
 }
 void DemoDetails(StackPanel panel)
 {
  if(DemoTable.Chosen is not { } demo){if(demos.Count>0)panel.Children.Add(Txt("No demo selected",12,MutedB));return;}
  var ok=demo.Supported;var start=demo.CanStart;panel.Children.Add(MapPicture(demo));panel.Children.Add(Txt(demo.Title,13,TextB,FontWeights.SemiBold));panel.Children.Add(At(Txt(demo.Subtitle,12,MutedB,null,double.PositiveInfinity,true),0,2,0,9));
  Facts(panel,demo.Facts.Select(f=>(f.Label,f.Value,(Brush)TextB)).Append(("Status",StatusCell(demo),StatusInk(demo))),StatusInk(demo));
  var estimate=!ok&&demo.PreparationState!=ReplayPreparationState.WaitingForResources?AutomaticReplayImport.Estimate(demo.Path):null;
  if(estimate is {Active:true} active)panel.Children.Add(ReadingBar(demo.Path,active));
  else if(estimate is {Active:false} queued)panel.Children.Add(QueueLine(demo.Path,queued));
  else if(!ok&&!demo.InspectionPending)
  {
   var reasonText=demo.PreparationState==ReplayPreparationState.Ready?"Finishing replay validation…":Needs(demo).Text??demo.UnsupportedReason??"This demo cannot be loaded by this build.";
   panel.Children.Add(At(Txt(reasonText,12,MutedB,null,double.PositiveInfinity,true),0,10));
  }
  if(!ok&&!demo.InspectionPending&&demo.NeedsTools)
   panel.Children.Add(At(Txt("This is not a problem with the replay itself. Director has not read it because the tools that read replays are not in this copy of the app.",12,MutedB,null,double.PositiveInfinity,true),0,6));
  var hasOptional=start&&ok&&demo.Sha256 is {Length:>0} optSha&&readiness?.HasOptionalParts(optSha)==true;
  if(ok&&!start)panel.Children.Add(At(Txt(demo.Prepared is null?"Looking at what this match needs…":"Prepare this match before you start a project with it. "+demo.ToPrepare,12,MutedB,null,double.PositiveInfinity,true),0,10));
  else if(ok&&demo.Note is { } note)panel.Children.Add(At(Txt(note,12,MutedB,null,double.PositiveInfinity,true),0,10));
  else if(hasOptional)panel.Children.Add(At(Txt("Ready to open. Skins, abilities, or sounds can still be prepared anytime.",12,MutedB,null,double.PositiveInfinity,true),0,10));
  if(ok&&demo.Layers.Count>0)
  {
   var layers=new WrapPanel{Margin=new(0,10,0,0)};
   foreach(var (label,present) in demo.Layers){var mark=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,14,3),ToolTip=present?null:"Not recorded or not prepared for this replay"};var g=Glyph(present?"\uE73E":"\uE738",9,present?ReadyB:DimB);g.Margin=new(0,1,5,0);mark.Children.Add(g);mark.Children.Add(Txt(label,11.5,present?MutedB:DimB));layers.Children.Add(mark);}
   panel.Children.Add(layers);
  }
  var top=12d;void Add(Pressable button,Action click){panel.Children.Add(Wide(button,top,click));top=8;}
  if(demo.NeedsTools)
  {
   Add(Primary("Open Setup","chosen-tools-setup"),()=>ShowSetup());
   Add(Secondary("Replay tools guide",null,"chosen-tools-guide"),()=>CrashReporter.OpenReport(AppVersion.BuildingPage));
  }
  else if(demo.NeedsRead&&!ok)
  {
   Add(Primary("Read replay","chosen-read"),()=>StartReadingDemo(demo));
  }
  if(start)Add(Primary("New project","chosen-new"),()=>StartFrom(demo));else if(ok&&demo.Prepared==false)Add(Primary("Prepare this match","chosen-prepare"),()=>PrepareMatch(demo));
  if(demo.PreparationState is { } preparation)
  {
   var needs=preparation is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets;void Prepare()=>PrepareMatch(demo);
   if(needs&&!ok)Add(Primary("Prepare this match","chosen-prepare"),Prepare);else if(start&&(demo.Note is not null||hasOptional))Add(Secondary(hasOptional?"Prepare skins & extras":"Prepare this match",null,"chosen-prepare"),Prepare);
   if(!ok&&preparation!=ReplayPreparationState.Ready)
   {
    if(estimate is {Active:false,Position:>1})Add(Secondary("Read next",null,"chosen-prioritize"),()=>AutomaticReplayImport.Prioritize(demo.Path));
    var ended=needs||preparation is ReplayPreparationState.Failed or ReplayPreparationState.Cancelled or ReplayPreparationState.UnsupportedVersion;
    Add(Secondary(ended?"Retry":"Cancel",null,"chosen-retry"),()=>{if(ended)AutomaticReplayImport.Retry(demo.Path);else AutomaticReplayImport.Cancel(demo.Path);});
   }
  }
  else if(hasOptional)
  {
   Add(Secondary("Prepare skins & extras",null,"chosen-prepare"),()=>PrepareMatch(demo));
  }
  if((ok||demo.NeedsAssets)&&demo.CanPrepareAgain&&demo.Sha256 is { } again)Add(ok?Secondary("Prepare again",null,"chosen-again"):Primary("Set up","chosen-again"),()=>AutomaticReplayImport.PrepareAgain(demo.Path,again));
  Add(Secondary("Open file location",null,"chosen-location"),()=>_=RevealAsync(demo.Path));
  if(demo.PreparationState is not null){var detailsButton=Secondary("Copy details",null,"chosen-details");Add(detailsButton,()=>{try{Clipboard.SetText(CrashReporter.RedactPaths(AutomaticReplayImport.Details(demo.Path)));FlashCopied(detailsButton);}catch(ExternalException){}});}
  if(liveRegistry&&!Same(demo.Path,ReplayPacks.Pearl.ReplayPath))
  {
   var cachedOnly=AutomaticReplayImport.IsCached(demo.Path);
   Add(Secondary("Remove / delete…",null,"chosen-delete"),()=>_=DeleteDemoAsync(demo,cachedOnly));
  }
 }
 enum DemoRemoveChoice { Cancel, HideOnly, DeleteCacheAndHide, DeleteFileAndCache }
 DemoRemoveChoice AskDemoRemoveChoice(DemoInfo demo,bool cachedOnly,long cacheBytes,long fileBytes)
 {
  var result=DemoRemoveChoice.Cancel;
  var name=AutomaticReplayImport.FileName(demo.Path);
  var win=new Window
  {
   Owner=this,Title="Remove demo",Width=480,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
   WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=InkB,Foreground=TextB,FontFamily=Body,FontSize=12,
   UseLayoutRounding=true
  };
  StudioWindow.DarkTitle(win);
  var page=new StackPanel{Margin=new(24)};
  page.Children.Add(Txt("Remove demo",15,TextB,FontWeights.SemiBold));
  page.Children.Add(At(Txt($"{demo.Title} · {name}",12,MutedB,null,double.PositiveInfinity,true),0,3,0,14));

  Pressable ChoiceCard(string title,string desc,uint accent,DemoRemoveChoice choice)
  {
   var bg=Live(Surface);var border=Live(Line);
   var t=Txt(title,12.5,accent==Danger?DangerB:TextB,FontWeights.SemiBold);
   var d=At(Txt(desc,11.5,MutedB,null,double.PositiveInfinity,true),0,2);
   var card=new Pressable
   {
    Background=bg,BorderBrush=border,BorderThickness=new(1),CornerRadius=new(4),
    Padding=new(12,10,12,10),Margin=new(0,0,0,8),Child=new StackPanel{Children={t,d}}
   };
   card.Restyle=s=>
   {
    bg.Color=Rgb(s.Down?Header:s.Hot?Raised:Surface);
    border.Color=s.IsKeyboardFocused?Rgb(accent):Rgb(s.Hot?LineHi:Line);
   };
   card.Click+=()=>{result=choice;win.Close();};
   return card;
  }

  static string FormatSize(long bytes)=>bytes>=1073741824L?$"{bytes/1073741824d:0.00} GB":bytes>=1048576L?$"{bytes/1048576d:0.1} MB":$"{Math.Max(1,bytes/1024L)} KB";

  if(!cachedOnly)
   page.Children.Add(ChoiceCard("Remove from Demos list","Hides this replay from the Demos menu only. Your .vrf file stays untouched on disk.",Accent,DemoRemoveChoice.HideOnly));
  if(cacheBytes>0||cachedOnly)
   page.Children.Add(ChoiceCard(cachedOnly?"Delete cached demo":"Free cache space & remove from list",
    cachedOnly?$"Deletes Director's cached match data ({FormatSize(cacheBytes)}) to free disk space."
     :$"Deletes Director's prepared cache ({FormatSize(cacheBytes)}) and hides from Demos. Keeps your .vrf file.",
    Amber,DemoRemoveChoice.DeleteCacheAndHide));
  if(!cachedOnly&&fileBytes>=0)
   page.Children.Add(ChoiceCard("Delete .vrf file from disk (Recycle Bin)",
    cacheBytes>0?$"Moves the .vrf file ({FormatSize(fileBytes)}) to the Recycle Bin and deletes its prepared cache ({FormatSize(cacheBytes)})."
     :$"Moves the .vrf file ({FormatSize(fileBytes)}) to the Recycle Bin. You can restore it from the Recycle Bin later.",
    Danger,DemoRemoveChoice.DeleteFileAndCache));

  var cancel=MapPreparationWindow.Push("Cancel",false,out _);
  cancel.HorizontalAlignment=HorizontalAlignment.Right;cancel.Margin=new(0,6,0,0);
  cancel.Click+=()=>win.Close();
  page.Children.Add(cancel);
  win.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){win.Close();e.Handled=true;}};
  win.Content=page;
  win.ShowDialog();
  return result;
 }
 async Task DeleteDemoAsync(DemoInfo demo,bool cachedOnly)
 {
  if(busy)return;
  var (cacheBytes,fileBytes)=await Task.Run(()=>
  {
   var cb=AutomaticReplayImport.CacheSizeBytes(demo.Sha256);
   long fb=-1;try{if(!cachedOnly&&File.Exists(demo.Path))fb=new FileInfo(demo.Path).Length;}catch{}
   return(cb,fb);
  });
  if(closed)return;
  var choice=AskDemoRemoveChoice(demo,cachedOnly,cacheBytes,fileBytes);
  if(choice==DemoRemoveChoice.Cancel||closed)return;
  if(named.TryGetValue("chosen-delete",out var button))button.IsEnabled=false;
  try
  {
   var deleteCache=choice is DemoRemoveChoice.DeleteCacheAndHide or DemoRemoveChoice.DeleteFileAndCache;
   var recycleFile=choice==DemoRemoveChoice.DeleteFileAndCache;
   if(deleteCache||recycleFile)
    await Task.Run(()=>AutomaticReplayImport.DeleteReplay(demo.Path,demo.Sha256,deleteCache,recycleFile));
   if(closed)return;
   if(choice is DemoRemoveChoice.HideOnly or DemoRemoveChoice.DeleteCacheAndHide&&!cachedOnly)
    HiddenDemos.Hide(demo.Path,demo.Sha256);
   manualDemos.RemoveAll(d=>Same(d.Path,demo.Path)||(demo.Sha256 is {Length:>0} sha&&string.Equals(d.Sha256,sha,StringComparison.OrdinalIgnoreCase)));
   if(requestedDemo is { } req&&(Same(req.Path,demo.Path)||(demo.Sha256 is {Length:>0} rsha&&string.Equals(req.Sha256,rsha,StringComparison.OrdinalIgnoreCase))))requestedDemo=null;
   if(discovery is { } worker&&recycleFile)await worker.ScanOnceAsync();
   if(!closed)
   {
    RefreshDemoList();
    var msg=choice switch
    {
     DemoRemoveChoice.HideOnly=>"Removed from Demos list (original .vrf kept).",
     DemoRemoveChoice.DeleteCacheAndHide=>cachedOnly?"Cached demo deleted.":"Cache freed and removed from Demos (.vrf kept).",
     _=>"Demo .vrf moved to Recycle Bin and cache cleared."
    };
    ShowTransientStatus(msg);
   }
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException)
  {if(!closed)ShowTransientStatus("Could not remove demo: "+error.Message,8);}
  finally{if(!closed&&named.TryGetValue("chosen-delete",out var b))b.IsEnabled=true;}
 }
 // How far the reading of this match is, with a time estimate. It moves by itself; the rest of the panel stays as it is.
 FrameworkElement ReadingBar(string path,ReplayPreparationEstimate now)
 {
  var percent=Txt("",12,TextB,FontWeights.SemiBold);var step=Txt("",12,MutedB);var eta=Txt("",11.5,MutedB);eta.Margin=new(0,6,0,0);
  DockPanel.SetDock(percent,Dock.Right);var fill=new Border{HorizontalAlignment=HorizontalAlignment.Left,Background=AccentB,CornerRadius=new(2)};
  var track=new Border{Height=4,Background=RaisedB,CornerRadius=new(2),Margin=new(0,6,0,0),Child=fill};var latest=now;
  void Show(ReplayPreparationEstimate p){latest=p;step.Text=p.Step;percent.Text=$"{Math.Floor(p.Done*100+1e-6):0}%";fill.Width=Math.Max(0,p.Done*track.ActualWidth);eta.Text=ActiveEta(p);eta.Visibility=eta.Text.Length==0?Visibility.Collapsed:Visibility.Visible;}
  Show(now);track.SizeChanged+=(_,_)=>Show(latest);
  var view=new StackPanel{Margin=new(0,10,0,2),Children={new DockPanel{Children={percent,step}},track,eta}};
  var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(500)};
  timer.Tick+=(_,_)=>{if(AutomaticReplayImport.Estimate(path) is {Active:true} p)Show(p);UpdateDemoCount();};view.Loaded+=(_,_)=>timer.Start();view.Unloaded+=(_,_)=>timer.Stop();return view;
 }
 static string ActiveEta(ReplayPreparationEstimate p)
 {
  var parts=new List<string>();if(p.Remaining>TimeSpan.Zero)parts.Add(Approx(p.Remaining)+" left");
  if(p.Waiting>0)parts.Add($"{p.Waiting} more waiting, {Approx(p.TotalLeft)} for all {p.Waiting+1}");
  return string.Join(" · ",parts);
 }
 FrameworkElement QueueLine(string path,ReplayPreparationEstimate now)
 {
  static string Format(ReplayPreparationEstimate p)
  {
   var text=(p.Position==1?"Next in line":"Waiting in line: "+p.Position+" of "+p.Waiting)+$". Starts in {Approx(p.StartsIn)}; {Approx(p.Remaining)} for this match.";
   if(p.Waiting>1)text+=$" {Approx(p.TotalLeft)} left for the whole line.";
   return text;
  }
  var view=At(Txt(Format(now),12,MutedB,null,double.PositiveInfinity,true),0,10);
  var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromSeconds(1)};
  timer.Tick+=(_,_)=>{if(AutomaticReplayImport.Estimate(path) is {Active:false} p)view.Text=Format(p);UpdateDemoCount();};
  view.Loaded+=(_,_)=>timer.Start();view.Unloaded+=(_,_)=>timer.Stop();return view;
 }
 static string Approx(TimeSpan span)
 {
  var seconds=span.TotalSeconds;if(seconds<45)return "under a minute";
  var minutes=Math.Max(1,(int)Math.Round(seconds/60d));
  if(minutes<60)return minutes==1?"about 1 minute":$"about {minutes} minutes";
  var hours=minutes/60;var rest=minutes%60;return rest==0?$"about {hours} h":$"about {hours} h {rest} min";
 }
 void PrepareMatch(DemoInfo demo)=>Prepare(new MatchPreparationWindow(this,demo));
 void Prepare(Window window){window.ShowDialog();readiness?.LookAgain();}
 void StartFrom(DemoInfo demo){if(busy)return;selectionAnchor=selected=demo;ShowNewProject(demo);}
 // Shows the file in Explorer, or its folder when the file itself is gone. The disk is asked off the UI thread, as a share may be slow.
 internal static Action<string>? RevealForChecks {get;set;}
 async Task RevealAsync(string path)
 {
  var folder=Path.GetDirectoryName(path)??"";
  var target=await ExistsAsync(()=>File.Exists(path)) is true?path:await ExistsAsync(()=>Directory.Exists(folder)) is true?folder:null;if(closed)return;
  if(target is null){ShowTransientStatus("This file and its folder are no longer there.");return;}
  if(RevealForChecks is { } seen){seen(target);return;}if(NativePlacement.Offscreen)return;
  try{Process.Start(new ProcessStartInfo("explorer.exe",target==path?$"/select,\"{path}\"":$"\"{folder}\""){UseShellExecute=true})?.Dispose();}
  catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception){ShowTransientStatus("Explorer could not open the folder. "+error.Message);}
 }
 // ---------- recent projects ----------
 // The list is read (and pruned) off the UI thread: File.Exists on a slow or offline share must never freeze the screen.
 internal Task? RecentsLoading {get;private set;}
 internal IReadOnlyList<RecentProject> RecentShown {get;private set;}=[];
 Task LoadRecents(object token)
 {
  var store=LoaderLaunch.Store;
  async Task<IReadOnlyList<RecentProject>?> Read()
  {
   IReadOnlyList<RecentProject> list;string? suggestion=null;
   try{(list,suggestion)=await Task.Run(()=>(store.Recent(),(string?)store.SuggestName()));}catch(Exception error)when(error is IOException or UnauthorizedAccessException){list=[];}
   if(suggestion is not null)suggestedName=suggestion;return homeToken==token&&!closed?list:null;
  }
  async Task Run(){if(await Read() is { } list){RecentShown=list;recentsRead=true;FillProjects();if(homeTab!="demos")FillPanel();}}
  var run=Run();return RecentsLoading=run;
 }
 async void RemoveRecent(RecentProject recent)
 {
  var store=LoaderLaunch.Store;if(named.TryGetValue("chosen-remove",out var button))button.IsEnabled=false;await Task.Run(()=>{try{store.Forget(recent.Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}});
  if(!closed&&PageName=="home"&&homeToken is { } token)await LoadRecents(token);
 }
 static string Ago(DateTimeOffset time)
 {
  var d=DateTimeOffset.UtcNow-time;if(d.TotalMinutes<1)return "Just now";if(d.TotalMinutes<60)return $"{(int)d.TotalMinutes} min ago";
  if(d.TotalHours<24)return (int)d.TotalHours==1?"1 hour ago":$"{(int)d.TotalHours} hours ago";if(d.TotalDays<2)return "Yesterday";if(d.TotalDays<7)return $"{(int)d.TotalDays} days ago";
  var day=time.ToLocalTime();return day.ToString(day.Year==DateTimeOffset.Now.Year?"d MMM":"d MMM yyyy",CultureInfo.InvariantCulture);
 }
}
