using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;
// Outliner "Moments" section: MatchMoments grouped by round (a Blender-outliner style list). Click selects, double-click activates (the
// studio jumps 2 s before), right-click asks for the context menu. Rows never take keyboard focus. The kind / player filter is a session
// preference (not saved in projects). Other players' moments are dimmed like on the timeline.
sealed partial class MomentsPanel : DockPanel
{
 readonly StackPanel rows=new(){Name="MomentsList",Margin=new(0,2,0,6)};readonly TextBlock count=new(){FontSize=10.5,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)};
 readonly Button filterButton,hunterButton;readonly ScrollViewer scroller;IReadOnlyList<MatchMoment> all=[];MatchData? match;SandboxMatchFeed? sandbox;int selectedPlayer=-1,selected=-1;
 static readonly HashSet<MomentKind> hidden=[];static bool onlySelectedPlayer;
 public event Action<MatchMoment>? Selected,Activated,ContextRequested;public event Action? FilterChanged,ClipsRequested;
 public IReadOnlyList<MatchMoment> Shown {get;private set;}=[];public int SelectedId=>selected;
 internal int RowCount=>rows.Children.OfType<Border>().Count(b=>b.Tag is MatchMoment);
 internal Border? RowForChecks(int id)=>rows.Children.OfType<Border>().FirstOrDefault(b=>b.Tag is MatchMoment m&&m.Id==id);
 internal static void ResetFilterForChecks(){hidden.Clear();onlySelectedPlayer=false;}
 internal void SetFilterForChecks(IEnumerable<MomentKind> hide,bool onlyPlayer){hidden.Clear();foreach(var k in hide)hidden.Add(k);onlySelectedPlayer=onlyPlayer;Rebuild();FilterChanged?.Invoke();}
 public MomentsPanel()
 {
  Name="MomentsPanel";Background=Brushes.Transparent;count.Foreground=Props.Muted;
  filterButton=StudioChrome.Icon("","Filter moments",OpenFilter,"MomentsFilter");
  hunterButton=StudioChrome.Icon("","Clip hunter: every kill in a sortable table",ToggleHunter,"MomentsHunter");
  var head=StudioChrome.Header("Moments",count,StudioChrome.Icon("","Render clips: every kill or moment you pick as its own file",()=>ClipsRequested?.Invoke(),"MomentsClips"),hunterButton,filterButton);DockPanel.SetDock(head,Dock.Top);Children.Add(head);
  Children.Add(scroller=new ScrollViewer{Name="MomentsScroller",Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
 }
 public void SetMoments(MatchData m,IReadOnlyList<MatchMoment> list,SandboxMatchFeed? sandboxFeed=null){match=m;all=list;sandbox=sandboxFeed;Rebuild();if(hunterMode)RebuildHunter();FilterChanged?.Invoke();}
 public void SetSelectedPlayer(int player){if(selectedPlayer==player)return;selectedPlayer=player;Rebuild();if(onlySelectedPlayer)FilterChanged?.Invoke();}
 // Selecting (here, from the timeline or by a jump) scrolls the row into view.
 public void Select(int id)
 {
  if(selected==id)return;selected=id;Border? row=null;
  foreach(var b in rows.Children.OfType<Border>())if(b.Tag is MatchMoment m){var on=m.Id==id;b.Background=on?Props.Ink("Selection",0xFF1C4A82):Brushes.Transparent;if(on)row=b;}
  if(row is not null)Dispatcher.BeginInvoke(()=>row.BringIntoView(new Rect(0,-26,1,row.ActualHeight+30)),System.Windows.Threading.DispatcherPriority.Loaded);
 }
 static bool Visible(MatchMoment m,int player)=>!hidden.Contains(m.Kind)&&(!onlySelectedPlayer||player<0||m.Player==player);
 void Rebuild()
 {
  Shown=[..all.Where(m=>Visible(m,selectedPlayer))];rows.Children.Clear();count.Text=Shown.Count==all.Count?Shown.Count.ToString(TimelineInk.Inv):$"{Shown.Count} / {all.Count}";
  filterButton.Foreground=hidden.Count>0||onlySelectedPlayer?Props.Ink("Accent",0xFF0E70E0):Props.Text;
  if(match is null)return;
  if(Shown.Count==0){rows.Children.Add(new TextBlock{Text=all.Count==0?(sandbox is not null?"No highlights in this clip.":"No moments in this replay."):"No moments match the filter.",Foreground=Props.Muted,FontSize=11,Margin=new(10,8,10,8),TextWrapping=TextWrapping.Wrap});return;}
  foreach(var group in Shown.GroupBy(m=>m.Round))
  {
   var head=new DockPanel{Margin=new(10,8,10,2)};
   if(sandbox is { } sb)
   {
    var sr=sb.Rounds.FirstOrDefault(x=>x.Number==group.Key);
    var when=new TextBlock{Text=sr is null?"":TimelineInk.Clock(sr.StartMs,false),FontSize=10,Foreground=Props.Muted};DockPanel.SetDock(when,Dock.Right);head.Children.Add(when);
    var title=new TextBlock{FontSize=10,FontWeight=FontWeights.SemiBold,Foreground=Props.Muted};title.Inlines.Add(new Run("SANDBOX CLIP"));
    head.Children.Add(title);
   }
   else
   {
    var r=match.Rounds.FirstOrDefault(x=>x.Number==group.Key);
    var when=new TextBlock{Text=r is null?"":TimelineInk.Clock(r.StartMs,false),FontSize=10,Foreground=Props.Muted};DockPanel.SetDock(when,Dock.Right);head.Children.Add(when);
    var title=new TextBlock{FontSize=10,FontWeight=FontWeights.SemiBold,Foreground=Props.Muted,ToolTip=r is null||!match.TeamsKnown?null:MatchTeams.Known(r.Winner)?r.WinnerInferred?"Round winner worked out from the eliminations and the spike":"Round winner recorded in the replay":"The replay does not show who won this round"};title.Inlines.Add(new Run(r is null?"OUTSIDE ROUNDS":$"ROUND {r.Number}"));
    if(r?.Winner is 'A' or 'B'){title.Inlines.Add(new Run($"  ·  {match.TeamName(r.Winner)} won"));if(r.WinnerInferred)title.Inlines.Add(new Run("  inferred"){FontWeight=FontWeights.Normal,FontStyle=FontStyles.Italic});}
    else if(r is not null&&match.TeamsKnown)title.Inlines.Add(new Run("  ·  –"));
    head.Children.Add(title);
   }
   rows.Children.Add(head);
   foreach(var m in group)rows.Children.Add(Row(m));
  }
 }
 Border Row(MatchMoment m)
 {
  var mt=match!;var mine=selectedPlayer<0||m.Player==selectedPlayer;
  var teamColor=sandbox is { } sb?sb.TeamColor(m.Player):(m.Player>=0&&m.Player<mt.Players.Count?TimelineInk.TeamColor(mt.Players[m.Player].Team):TimelineInk.NoTeam);
  var playerName=sandbox is { } sb2?sb2.Name(m.Player):MatchMoments.Name(mt,m.Player);
  var grid=new Grid{Height=22};foreach(var w in new[]{new GridLength(3),new GridLength(64),new GridLength(1,GridUnitType.Star),GridLength.Auto})grid.ColumnDefinitions.Add(new(){Width=w});
  grid.Children.Add(new Border{Background=TimelineInk.B(teamColor),Margin=new(0,3,0,3),Opacity=mine?1:.5});
  // equal-width badges keep the player names in one column
  var pill=new Border{Background=TimelineInk.B(m.Argb),CornerRadius=new(3),Width=48,Height=15,Padding=new(2,0,2,0),Margin=new(7,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Opacity=mine?1:.55,
   Child=new TextBlock{Text=m.Badge,FontSize=9.5,FontWeight=FontWeights.Bold,Foreground=TimelineInk.B(0xFF0E1114),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
  Grid.SetColumn(pill,1);grid.Children.Add(pill);
  var name=new TextBlock{FontSize=11.5,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=mine?Props.Text:Props.Muted};name.Inlines.Add(new Run(playerName));
  if(m.Derived)name.Inlines.Add(new Run("  derived"){FontSize=10,FontStyle=FontStyles.Italic,Foreground=Props.Muted});
  Grid.SetColumn(name,2);grid.Children.Add(name);
  var time=new TextBlock{Text=TimelineInk.Clock(m.StartMs,false),FontSize=10.5,Foreground=Props.Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(6,0,10,0)};Grid.SetColumn(time,3);grid.Children.Add(time);
  var span=m.EndMs>m.StartMs?$"{TimelineInk.Clock(m.StartMs)} – {TimelineInk.Clock(m.EndMs)}":TimelineInk.Clock(m.StartMs);
  var row=new Border{Child=grid,Tag=m,Cursor=Cursors.Hand,Margin=new(4,0,4,0),CornerRadius=new(2),Background=m.Id==selected?Props.Ink("Selection",0xFF1C4A82):Brushes.Transparent,Focusable=false,
   ToolTip=$"{m.Title}{(m.Derived?" (derived)":"")}\n{m.Detail}\n{span}\n{m.Basis}\nDouble-click: go 2 s before · right-click: options"};
  row.MouseEnter+=(s,e)=>{if(m.Id!=selected)row.Background=TimelineInk.B(0x1EFFFFFF);};row.MouseLeave+=(s,e)=>{if(m.Id!=selected)row.Background=Brushes.Transparent;};
  row.MouseLeftButtonDown+=(s,e)=>{Select(m.Id);Selected?.Invoke(m);if(e.ClickCount==2)Activated?.Invoke(m);e.Handled=true;};
  row.MouseRightButtonUp+=(s,e)=>{Select(m.Id);Selected?.Invoke(m);ContextRequested?.Invoke(m);e.Handled=true;};
  return row;
 }
 internal Action<ContextMenu>? MenuForChecks {get;set;}
 internal void OpenFilterForChecks()=>OpenFilter();
 void OpenFilter()
 {
  var menu=new ContextMenu{PlacementTarget=filterButton,Placement=PlacementMode.Bottom};
  foreach(var kind in Enum.GetValues<MomentKind>())
  {
   var n=all.Count(m=>m.Kind==kind);var item=new MenuItem{Header=MatchMoments.KindLabel(kind),IsCheckable=true,IsChecked=!hidden.Contains(kind),InputGestureText=n.ToString(TimelineInk.Inv),StaysOpenOnClick=true};
   item.Click+=(s,e)=>{if(item.IsChecked)hidden.Remove(kind);else hidden.Add(kind);Rebuild();FilterChanged?.Invoke();};menu.Items.Add(item);
  }
  menu.Items.Add(new Separator());
  var only=new MenuItem{Header="Only the selected player",IsCheckable=true,IsChecked=onlySelectedPlayer,StaysOpenOnClick=true};only.Click+=(s,e)=>{onlySelectedPlayer=only.IsChecked;Rebuild();FilterChanged?.Invoke();};menu.Items.Add(only);
  var reset=new MenuItem{Header="Show all moments"};reset.Click+=(s,e)=>{hidden.Clear();onlySelectedPlayer=false;Rebuild();FilterChanged?.Invoke();};menu.Items.Add(reset);
  if(MenuForChecks is { } hook)hook(menu);else menu.IsOpen=true;
 }
}
