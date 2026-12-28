using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantMvm;

// The players of the match as a list in the left panel: team A, team B, then players without a known team, each team under its name and
// what it does this round. A row shows the team colour, the agent label, a POV badge on the recording player and K/D; the eye at its end
// hides or shows that player in the picture. Click selects and raises PlayerSelected(index into the list given to SetPlayers). Labels are
// agent + number only; no person names. The hover text says what is recorded vs inferred (TimelinePlayer flags); a player known only by its
// agent codename gets a dim "codename" tag. Right-click a row: Show only this player / Hide or Show this player / Show all players
// (VisibilityRequested); hidden rows are dimmed and keep their eye. A click on a team's heading folds its rows away; the heading then names
// the selected player if that is one of them.
sealed class PlayersList : FrameworkElement
{
 public const double RowHeight=24,CaptionHeight=22,TeamGap=8,EyeWidth=24;const double Edge=4;
 const int None=-1;
 IReadOnlyList<TimelinePlayer> players=[];int selected=-1,hover=None,pressed=None;bool eyeHover,eyePressed;char? teamHover,teamPressed;readonly ToolTip tip=new();
 readonly Dictionary<(string,double,Brush,bool,double),FormattedText> texts=[];
 public event Action<int>? PlayerSelected;
 public event Action<int,PlayerVisibility.Command>? VisibilityRequested;
 IReadOnlyCollection<int> hidden=[];
 internal const double HiddenOpacity=.38;
 public int Selected=>selected;
 internal string SelectedName=>selected<0?"":$"{TimelineInk.Agent(players[selected].Label)} {TimelineInk.Tag(players[selected].Label)}".Trim();
 internal Func<Point>? PointerForChecks;internal int RenderCount {get;private set;}internal string? HoverText {get;private set;}
 static Brush B(uint argb)=>TimelineInk.B(argb);
 static readonly Brush RowHover=B(0xFF2A2A2A),RowSelected=B(0xFF1C4A82),Text=B(0xFFD4D4D4),White=B(0xFFFFFFFF),Label=B(0xFF8C8C8C),LabelSelected=B(0xFFB9CDE4),Keycap=B(0xFFA2ADB4),KeycapInk=B(0xFF12161A);
 static readonly Pen DividerPen=TimelineInk.P(0xFF303030,1);
 public PlayersList(){Name="PlayersList";ClipToBounds=true;Focusable=false;ToolTip=tip;ToolTipService.SetInitialShowDelay(this,350);ToolTipService.SetIsEnabled(this,false);}
 // The heading over each team's rows: its name and what it does in the current round. Null = no heading (unknown teams, a clip).
 readonly Dictionary<char,(string Name,string Side)> captions=[];
 public void SetTeams((string Name,string Side)? a,(string Name,string Side)? b)
 {
  var changed=false;foreach(var (team,caption) in new[]{('A',a),('B',b)}){if((captions.TryGetValue(team,out var old)?old:((string,string)?)null)==caption)continue;changed=true;if(caption is { } c)captions[team]=c;else captions.Remove(team);}
  if(changed)Changed();
 }
 public void SetPlayers(IReadOnlyList<TimelinePlayer> list,int selectedIndex){players=list;selected=selectedIndex>=0&&selectedIndex<list.Count?selectedIndex:-1;hover=pressed=None;Changed();}
 void Changed(){InvalidateMeasure();InvalidateVisual();}
 // Only a team with a heading can fold: without one there would be nothing left to open it with.
 internal bool IsFolded(char team)=>captions.ContainsKey(team)&&SideFolds.Is("Team"+team);
 internal void Fold(char team,bool folded){SideFolds.Set("Team"+team,folded);hover=None;eyeHover=false;Changed();}
 // Hidden rows draw dimmed; the set is the project's (PlayerVisibility.cs).
 public void SetHidden(IReadOnlyCollection<int>? players){var next=players??[];if(hidden.Count==next.Count&&hidden.All(next.Contains))return;hidden=[..next];InvalidateVisual();}
 internal bool IsHidden(int index)=>hidden.Contains(index);
 // Checks inspect a menu instead of opening it (off-screen popups would still need a desktop).
 internal Action<ContextMenu>? MenuForChecks {get;set;}
 internal ContextMenu? OpenMenuForChecks(int index){ContextMenu? shown=null;var hook=MenuForChecks;MenuForChecks=m=>shown=m;try{OpenMenu(index);}finally{MenuForChecks=hook;}return shown;}
 void OpenMenu(int index)
 {
  if(index<0||index>=players.Count||players[index].IsSceneActor)return;var menu=new ContextMenu{PlacementTarget=this};
  void Add(PlayerVisibility.Command command,bool enabled=true){var item=new MenuItem{Header=PlayerVisibility.MenuText(command),IsEnabled=enabled};item.Click+=(s,e)=>VisibilityRequested?.Invoke(index,command);menu.Items.Add(item);}
  Add(PlayerVisibility.Command.ShowOnly,players.Count>1&&(hidden.Contains(index)||hidden.Count<players.Count-1));Add(hidden.Contains(index)?PlayerVisibility.Command.Show:PlayerVisibility.Command.Hide);
  menu.Items.Add(new Separator());Add(PlayerVisibility.Command.ShowAll,hidden.Count>0);
  if(MenuForChecks is { } hook)hook(menu);else menu.IsOpen=true;
 }
 public void Cycle(int direction)
 {
  if(players.Count==0)return;var order=TimelineInk.TeamOrder(players);var at=Array.IndexOf(order,selected);
  Select(at<0?(direction>0?order[0]:order[^1]):order[((at+Math.Sign(direction))%order.Length+order.Length)%order.Length]);
 }
 void Select(int index){if(index<0||index>=players.Count)return;selected=index;InvalidateVisual();PlayerSelected?.Invoke(index);}
 protected override Size MeasureOverride(Size available)=>new(double.IsInfinity(available.Width)?228:available.Width,Layout().Height);
 (List<(int Index,Rect Rect)> Rows,List<double> Dividers,List<(char Team,Rect Rect)> Captions,double Height) Layout()
 {
  var w=ActualWidth;var order=TimelineInk.TeamOrder(players);var rows=new List<(int,Rect)>();var dividers=new List<double>();var named=new List<(char,Rect)>();if(order.Length==0)return(rows,dividers,named,RowHeight+2*Edge);
  bool Splits(int k)=>players[order[k]] is var p&&players[order[k-1]].Team is var before&&p.Team!=before&&(before=='A'||p.Team!='?'||!p.IsSceneActor);var y=Edge;
  for(var k=0;k<order.Length;k++)
  {
   var team=players[order[k]].Team;var first=k==0||players[order[k-1]].Team!=team;if(k>0&&Splits(k)){dividers.Add(y+TeamGap/2);y+=TeamGap;}
   if(first&&captions.ContainsKey(team)){named.Add((team,new Rect(0,y,w,CaptionHeight)));y+=CaptionHeight;}
   if(IsFolded(team))continue;rows.Add((order[k],new Rect(0,y,w,RowHeight)));y+=RowHeight;
  }
  return(rows,dividers,named,y+Edge);
 }
 int HitAt(Point p){if(p.X<0||p.X>=ActualWidth)return None;foreach(var (i,r) in Layout().Rows)if(p.Y>=r.Top&&p.Y<r.Bottom)return i;return None;}
 char? TeamAt(Point p){if(p.X<0||p.X>=ActualWidth)return null;foreach(var (team,r) in Layout().Captions)if(p.Y>=r.Top&&p.Y<r.Bottom)return team;return null;}
 bool OnEye(int index,Point p)=>index>=0&&!players[index].IsSceneActor&&p.X>=ActualWidth-EyeWidth;
 internal Rect? RowRectForChecks(int index)=>Layout().Rows.Where(c=>c.Index==index).Select(c=>(Rect?)c.Rect).FirstOrDefault();
 internal IReadOnlyList<(char Team,string Name,string Side,Rect Rect)> CaptionsForChecks()=>[..Layout().Captions.Select(c=>(c.Team,captions[c.Team].Name,captions[c.Team].Side,c.Rect))];
 internal int DividersForChecks=>Layout().Dividers.Count;
 FormattedText T(string s,double size,Brush brush,bool bold=false)
 {
  var dip=VisualTreeHelper.GetDpi(this).PixelsPerDip;var key=(s,size,brush,bold,dip);if(texts.TryGetValue(key,out var t))return t;if(texts.Count>1000)texts.Clear();
  t=new FormattedText(s,TimelineInk.Inv,FlowDirection.LeftToRight,bold?TimelineInk.UiBold:TimelineInk.Ui,size,brush,dip);texts[key]=t;return t;
 }
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){texts.Clear();base.OnDpiChanged(oldDpi,newDpi);}
 protected override void OnRender(DrawingContext dc)
 {
  RenderCount++;var w=ActualWidth;dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,ActualHeight));
  if(players.Count==0){var t=T("No players loaded",11,Label);dc.DrawText(t,new Point(12,(ActualHeight-t.Height)/2));return;}
  var (rows,dividers,named,_)=Layout();foreach(var y in dividers)dc.DrawLine(DividerPen,new Point(12,Math.Round(y)+.5),new Point(w-12,Math.Round(y)+.5));
  foreach(var (team,r) in named)
  {
   var (name,side)=captions[team];var folded=IsFolded(team);var over=teamHover==team;if(over)dc.DrawRectangle(RowHover,null,r);var t=T(name,11,B(TimelineInk.TeamColor(team)),true);var y=Math.Round(r.Y+(r.Height-t.Height)/2);dc.DrawText(t,new Point(23,y));
   var arrow=new FormattedText(folded?"\uE76C":"\uE70D",TimelineInk.Inv,FlowDirection.LeftToRight,TimelineInk.Icons,8,over?White:Label,VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(arrow,new Point(9,Math.Round(r.Y+(r.Height-arrow.Height)/2)));
   var end=23+t.Width;if(side.Length>0&&T(side,11,Label) is var s&&end+6+s.Width<w-8){dc.DrawText(s,new Point(end+6,y));end+=6+s.Width;}
   if(folded&&selected>=0&&players[selected].Team==team&&T(SelectedName,11,Text) is var who&&end+12+who.Width<w-12)dc.DrawText(who,new Point(w-12-who.Width,y));
  }
  foreach(var (i,r) in rows)DrawRow(dc,i,r);
 }
 void DrawRow(DrawingContext dc,int i,Rect r)
 {
  var p=players[i];var sel=i==selected;var mid=r.Y+r.Height/2;var gone=hidden.Contains(i);if(sel||i==hover)dc.DrawRectangle(sel?RowSelected:RowHover,null,r);
  if(gone)dc.PushOpacity(HiddenOpacity);try{DrawPlayer(dc,p,r,sel,mid);}finally{if(gone)dc.Pop();}
  if(p.IsSceneActor||!gone&&i!=hover)return;var eye=new FormattedText(gone?"\uED1A":"\uE7B3",TimelineInk.Inv,FlowDirection.LeftToRight,TimelineInk.Icons,11,i==hover&&eyeHover?White:sel?LabelSelected:Label,VisualTreeHelper.GetDpi(this).PixelsPerDip);
  dc.DrawText(eye,new Point(Math.Round(r.Right-EyeWidth+(EyeWidth-eye.Width)/2),Math.Round(mid-eye.Height/2)));
 }
 void DrawPlayer(DrawingContext dc,TimelinePlayer p,Rect r,bool sel,double mid)
 {
  dc.DrawRoundedRectangle(B(p.ColorArgb),null,new Rect(r.X+12,r.Y+4,3,r.Height-8),1.5,1.5);var dim=sel?LabelSelected:Label;
  var agent=TimelineInk.Agent(p.Label);var tag=TimelineInk.Tag(p.Label);var x=r.X+23;
  var kd=T(p.IsSceneActor&&p.Team=='?'?"actor":$"{p.Kills}/{p.Deaths}",11,sel?White:dim);var right=r.Right-EyeWidth-4-kd.Width;dc.DrawText(kd,new Point(right,Math.Round(mid-kd.Height/2)));var room=right-6;
  var name=new FormattedText(agent,TimelineInk.Inv,FlowDirection.LeftToRight,sel?TimelineInk.UiBold:TimelineInk.Ui,12,sel?White:Text,VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(8,room-x),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
  dc.DrawText(name,new Point(x,Math.Round(mid-name.Height/2)));x+=name.Width+5;
  if(p.IsRecording&&T("POV",8.5,KeycapInk,true) is var b&&x+b.Width+8<=room){dc.DrawRoundedRectangle(Keycap,null,new Rect(room-b.Width-8,Math.Round(mid-6),b.Width+8,12),3,3);dc.DrawText(b,new Point(room-b.Width-4,Math.Round(mid-b.Height/2)));room-=b.Width+12;}
  if(tag.Length>0){var t=T(tag,10,dim);if(x+t.Width<=room){dc.DrawText(t,new Point(x,Math.Round(mid-t.Height/2)+1));x+=t.Width+4;}}
  if(p.CodenameOnly){var c=T("codename",9,dim);if(x+c.Width<=room)dc.DrawText(c,new Point(x,Math.Round(mid-c.Height/2)+1));}
 }
 string? Describe(int hit)
 {
  if(hit<0)return null;var p=players[hit];var gone=hidden.Contains(hit);if(eyeHover)return gone?"Show this player in the picture":"Hide this player in the picture";
  if(p.IsSceneActor&&p.Team is 'A' or 'B')return $"{p.Label}{(p.IsRecording?" · POV actor":" · sandbox bot")}\nK/D {p.Kills}/{p.Deaths} (this clip)\nAgent: {p.Codename}";
  if(p.IsSceneActor)return $"{p.Label} · actor POV\n{p.Codename}";
  return $"{p.Label}{(p.IsRecording?" · recording player (POV)":"")}{(gone?" · hidden":"")}\nK/D {p.Kills}/{p.Deaths} (whole match)\n{TimelineInk.AgentNote(p)}\n{TimelineInk.TeamNote(p)}\nPerson names are not decoded";
 }
 Point Pos(MouseEventArgs e)=>PointerForChecks?.Invoke()??e.GetPosition(this);
 protected override void OnMouseMove(MouseEventArgs e)
 {
  var at=Pos(e);var hit=HitAt(at);var eye=OnEye(hit,at);var team=TeamAt(at);Cursor=hit==None&&team is null?Cursors.Arrow:Cursors.Hand;if(hit==hover&&eye==eyeHover&&team==teamHover)return;hover=hit;eyeHover=eye;teamHover=team;HoverText=Describe(hit);
  tip.Content=HoverText;ToolTipService.SetIsEnabled(this,HoverText is not null);InvalidateVisual();
 }
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(hover==None&&teamHover is null)return;hover=None;eyeHover=false;teamHover=null;HoverText=null;ToolTipService.SetIsEnabled(this,false);InvalidateVisual();}
 protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){var hit=HitAt(Pos(e));if(hit<0)return;e.Handled=true;OpenMenu(hit);}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){var at=Pos(e);pressed=HitAt(at);eyePressed=OnEye(pressed,at);teamPressed=TeamAt(at);if(pressed==None&&teamPressed is null)return;CaptureMouse();e.Handled=true;}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
 {
  var at=Pos(e);var hit=HitAt(at);var was=pressed;pressed=None;var team=teamPressed;teamPressed=null;if(IsMouseCaptured)ReleaseMouseCapture();
  if(team is { } pressedTeam){if(TeamAt(at)==team){e.Handled=true;Fold(pressedTeam,!IsFolded(pressedTeam));}return;}
 if(was==None||hit!=was||OnEye(hit,at)!=eyePressed)return;e.Handled=true;
  if(eyePressed)VisibilityRequested?.Invoke(hit,hidden.Contains(hit)?PlayerVisibility.Command.Show:PlayerVisibility.Command.Hide);else Select(hit);
 }
}
