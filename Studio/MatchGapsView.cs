using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
namespace ValorantMvm;

// The one line about what this match lacks ("Missing for this match: Haven map, 2 skins, game sounds"), in the Studio, Render and Render
// clips windows. It is not there when nothing is missing. A flat stand-in map turns it amber. MatchGaps.cs holds the rows.
sealed class MatchGapsLine:Border
{
 static readonly HashSet<long> dismissed=[];
 static Brush Amber=>Props.Ink("Key",0xFFF0A330);
 readonly TextBlock text=Props.Label("");readonly bool closable;bool shown=true;
 // Off while the panels are hidden (fly mode, clean playback).
 internal bool Shown{set{shown=value;Refresh();}}
 internal string Line=>text.Text;internal bool FlatMap {get;private set;}
 internal MatchGapsLine(Window owner,bool closable)
 {
  this.closable=closable;Name="MatchGapsLine";Background=TimelineInk.B(0xFF242424);BorderBrush=Props.Ink("Divider",0xFF0A0A0A);BorderThickness=new(0,0,0,1);Padding=new(12,2,6,2);
  var row=new DockPanel();var tools=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tools,Dock.Right);row.Children.Add(tools);text.Name="MatchGapsText";row.Children.Add(text);Child=row;
  Button Tool(string label,string name,Action action,string? tip=null){var b=new Button{Name=name,Content=label,ToolTip=tip,Focusable=false,Padding=new(9,2,9,2),Margin=new(6,0,0,0),FontSize=11.5};b.Click+=(s,e)=>action();tools.Children.Add(b);return b;}
  Tool("What this match shows","MatchGapsShow",()=>MatchGapsWindow.Open(owner));Tool("Prepare…","MatchGapsPrepare",()=>Prepare(owner));
  if(closable)tools.Children.Add(StudioChrome.Icon("\uE711","Hide this line",()=>{dismissed.Add(ReplayPacks.ActiveSelection.Version);Refresh();},"MatchGapsHide"));
  void Update()=>Dispatcher.BeginInvoke(Refresh);MatchGaps.Changed+=Update;owner.Closed+=(s,e)=>MatchGaps.Changed-=Update;Refresh();
 }
 internal void Refresh()
 {
  var line=MatchGaps.Line(MatchGaps.Rows);FlatMap=ReplayPacks.MapFor(ReplayPacks.Active) is {Placeholder:true};text.Text=line??"";text.ToolTip=line;AutomationProperties.SetName(this,line??"");
  text.Foreground=FlatMap?Amber:Props.Text;Visibility=line is null||!shown||closable&&dismissed.Contains(ReplayPacks.ActiveSelection.Version)?Visibility.Collapsed:Visibility.Visible;
 }
 // Prepare opens on the map when the map is missing, else on the agents and guns.
 internal static void Prepare(Window owner)
 {
  var window=new MapPreparationWindow(owner);window.Select(PrepareTarget(MatchGaps.Rows,ReplayPacks.Active));window.ShowDialog();
 }
 internal static (string Name,string Package) PrepareTarget(IEnumerable<MatchGap> rows,ReplayPack pack)=>rows.Any(r=>r.Kind==MatchGaps.Map&&r.Mark!=GapMark.Exact)?(pack.MapName,$"/Game/Maps/{pack.MapCodename}/{pack.MapCodename}"):(MapPreparationPlan.CharactersName,MapPreparationPlan.Characters);
}
// "What this match shows": every feature with its mark.
sealed class MatchGapsWindow:Window
{
 static MatchGapsWindow? open;readonly StackPanel rows=new(){Name="MatchGapsRows",Margin=new(16,12,12,12)};
 internal static void Open(Window owner)
 {
  if(open is not null){open.Activate();return;}
  open=new(owner);if(NativePlacement.Offscreen){open.WindowStartupLocation=WindowStartupLocation.Manual;open.Left=NativePlacement.Left;open.Top=NativePlacement.Top;}open.Closed+=(s,e)=>open=null;open.Show();
 }
 internal MatchGapsWindow(Window owner)
 {
  Owner=owner;Title="What this match shows";Width=620;Height=560;MinWidth=460;MinHeight=300;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;Background=Props.Ink("Panel",0xFF1C1C1C);StudioWindow.DarkTitle(this);
  var root=new DockPanel();Content=root;var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,10,16,14)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
  var prepare=new Button{Name="MatchGapsPanelPrepare",Content="Prepare…",MinWidth=90};prepare.Click+=(s,e)=>MatchGapsLine.Prepare(this);var close=new Button{Content="Close",MinWidth=90,IsCancel=true,Margin=new(6,0,0,0)};close.Click+=(s,e)=>Close();footer.Children.Add(prepare);footer.Children.Add(close);
  root.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  void Update()=>Dispatcher.BeginInvoke(()=>Fill(MatchGaps.Rows));MatchGaps.Changed+=Update;Closed+=(s,e)=>MatchGaps.Changed-=Update;Fill(MatchGaps.Rows);
 }
 internal void Fill(IReadOnlyList<MatchGap> all)
 {
  rows.Children.Clear();string? last=null;
  foreach(var row in all)
  {
   var line=new Grid{Margin=new(0,row.Kind==last?0:5,0,3)};line.ColumnDefinitions.Add(new(){Width=new GridLength(130)});line.ColumnDefinitions.Add(new());line.ColumnDefinitions.Add(new(){Width=new GridLength(84)});
   var kind=Props.Label(row.Kind==last?"":row.Kind);kind.Foreground=Props.RowLabel;kind.VerticalAlignment=VerticalAlignment.Top;line.Children.Add(kind);last=row.Kind;
   var words=new StackPanel();words.Children.Add(Props.Label(row.Text.Length==0?"":char.ToUpperInvariant(row.Text[0])+row.Text[1..]));if(row.Note.Length>0){var note=Props.Label(row.Note,true,10.5);note.TextWrapping=TextWrapping.Wrap;note.TextTrimming=TextTrimming.None;words.Children.Add(note);}Grid.SetColumn(words,1);line.Children.Add(words);
   var mark=Props.Label(MatchGaps.Label(row.Mark),row.Mark==GapMark.Exact);mark.VerticalAlignment=VerticalAlignment.Top;mark.HorizontalAlignment=HorizontalAlignment.Right;if(row.Mark==GapMark.Missing)mark.Foreground=Props.Ink("Key",0xFFF0A330);Grid.SetColumn(mark,2);line.Children.Add(mark);
   rows.Children.Add(line);
  }
 }
}
