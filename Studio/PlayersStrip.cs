using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantMvm;

// Player chips above the timeline: team A on the left, team B on the right (players without a known team after them), ◀ ▶ cycle through them (A then B, wrapping). A chip shows
// the team colour, the agent label, K/D and a POV badge on the recording player; the selected chip is highlighted. Click selects and
// raises PlayerSelected(index into the list given to SetPlayers). Labels are agent + team + number only; no person names. The hover text
// says what is recorded vs inferred (TimelinePlayer flags); a player known only by its agent codename gets a dim "codename" tag.
// Right-click a chip: Show only this player / Hide or Show this player / Show all players (VisibilityRequested); hidden chips are dimmed.
sealed class PlayersStrip : FrameworkElement
{
 public const double StripHeight=40,ArrowWidth=26,ChipGap=4,TeamGap=22,MaxChip=156,MinChip=58;
 const int None=-1,Prev=-2,Next=-3;
 IReadOnlyList<TimelinePlayer> players=[];int selected=-1,hover=None,pressed=None;readonly ToolTip tip=new();
 readonly Dictionary<(string,double,Brush,bool,double),FormattedText> texts=[];
 public event Action<int>? PlayerSelected;
 public event Action<int,PlayerVisibility.Command>? VisibilityRequested;
 IReadOnlyCollection<int> hidden=[];
 internal const double HiddenOpacity=.38;
 public int Selected=>selected;
 internal Func<Point>? PointerForChecks;internal int RenderCount {get;private set;}internal string? HoverText {get;private set;}
 static Brush B(uint argb)=>TimelineInk.B(argb);
 static readonly Brush Back=B(0xFF1A1A1A),Chip=B(0xFF232323),ChipHover=B(0xFF2C2C2C),ChipSelected=B(0xFF203246),Arrow=B(0xFF262626),ArrowHover=B(0xFF343434),Text=B(0xFFD4D4D4),White=B(0xFFFFFFFF),
  Label=B(0xFF8C8C8C),Keycap=B(0xFFA2ADB4),KeycapInk=B(0xFF12161A);
 static readonly Pen ChipPen=TimelineInk.P(0xFF303030,1),SelectedPen=TimelineInk.P(0xFF3A78B8,1.5),LinePen=TimelineInk.P(0xFF101010,1),DividerPen=TimelineInk.P(0xFF353535,1);
 public PlayersStrip(){ClipToBounds=true;Focusable=false;ToolTip=tip;ToolTipService.SetInitialShowDelay(this,350);ToolTipService.SetIsEnabled(this,false);}
 // What stands next to each team's chips: its name and what it does in the current round. Null = nothing (unknown teams, a clip).
 readonly Dictionary<char,(string Name,string Side)> captions=[];
 public void SetTeams((string Name,string Side)? a,(string Name,string Side)? b)
 {
  var changed=false;foreach(var (team,caption) in new[]{('A',a),('B',b)}){if((captions.TryGetValue(team,out var old)?old:((string,string)?)null)==caption)continue;changed=true;if(caption is { } c)captions[team]=c;else captions.Remove(team);}
  if(changed)InvalidateVisual();
 }
 public void SetPlayers(IReadOnlyList<TimelinePlayer> list,int selectedIndex){players=list;selected=selectedIndex>=0&&selectedIndex<list.Count?selectedIndex:-1;hover=pressed=None;InvalidateVisual();}
 // Hidden chips draw dimmed; the set is the project's (PlayerVisibility.cs).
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
 protected override Size MeasureOverride(Size available)=>new(double.IsInfinity(available.Width)?600:available.Width,StripHeight);
 // ◀ A [A chips] | [B chips] B | [players without a team] ▶, centred; chips shrink with the width, the team names go first
 (Rect Prev,Rect Next,List<(int Index,Rect Rect)> Chips,List<double> Dividers,List<(char Team,Rect Rect)> Captions) Layout()
 {
  var w=ActualWidth;var order=TimelineInk.TeamOrder(players);var n=order.Length;
  bool Splits(int k)=>k>0&&players[order[k]] is var p&&players[order[k-1]].Team is var before&&p.Team!=before&&(before=='A'||p.Team!='?'||!p.IsSceneActor);var splits=Enumerable.Range(0,n).Count(Splits);
  double Caption(char team)=>captions.TryGetValue(team,out var c)&&players.Any(p=>p.Team==team)?Math.Ceiling(Math.Max(T(c.Name,11,CaptionInk(team),true).Width,T(c.Side,10,Label).Width))+10:0;
  var fixedW=2*(ArrowWidth+8)+splits*TeamGap+ChipGap*Math.Max(0,n-1-splits);var (nameA,nameB)=(Caption('A'),Caption('B'));if(n==0||(w-fixedW-nameA-nameB-8)/n<MinChip)nameA=nameB=0;fixedW+=nameA+nameB;var chip=n==0?0:Math.Clamp((w-fixedW-8)/n,MinChip,MaxChip);
  var x=Math.Max(0,(w-(fixedW+chip*n))/2);var prev=new Rect(x,7,ArrowWidth,StripHeight-14);x+=ArrowWidth+8;var chips=new List<(int,Rect)>();var dividers=new List<double>();var named=new List<(char,Rect)>();
  if(nameA>0){named.Add(('A',new Rect(x,5,nameA-8,StripHeight-10)));x+=nameA;}
  for(var k=0;k<n;k++)
  {
   if(Splits(k)){dividers.Add(x-ChipGap+TeamGap/2);x+=TeamGap-ChipGap;}chips.Add((order[k],new Rect(x,5,chip,StripHeight-10)));x+=chip+ChipGap;
   if(nameB>0&&players[order[k]].Team=='B'&&(k==n-1||players[order[k+1]].Team!='B')){named.Add(('B',new Rect(x+4,5,nameB-8,StripHeight-10)));x+=nameB;}
  }
  x+=8-ChipGap;return(prev,new Rect(x,7,ArrowWidth,StripHeight-14),chips,dividers,named);
 }
 int HitAt(Point p){var (prev,next,chips,_,_)=Layout();if(prev.Contains(p))return Prev;if(next.Contains(p))return Next;foreach(var (i,r) in chips)if(r.Contains(p))return i;return None;}
 internal Rect? ChipRectForChecks(int index)=>Layout().Chips.Where(c=>c.Index==index).Select(c=>(Rect?)c.Rect).FirstOrDefault();
 internal (Rect Prev,Rect Next) ArrowRectsForChecks(){var l=Layout();return(l.Prev,l.Next);}
 FormattedText T(string s,double size,Brush brush,bool bold=false)
 {
  var dip=VisualTreeHelper.GetDpi(this).PixelsPerDip;var key=(s,size,brush,bold,dip);if(texts.TryGetValue(key,out var t))return t;if(texts.Count>1000)texts.Clear();
  t=new FormattedText(s,TimelineInk.Inv,FlowDirection.LeftToRight,bold?TimelineInk.UiBold:TimelineInk.Ui,size,brush,dip);texts[key]=t;return t;
 }
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){texts.Clear();base.OnDpiChanged(oldDpi,newDpi);}
 protected override void OnRender(DrawingContext dc)
 {
  RenderCount++;var w=ActualWidth;var h=ActualHeight;dc.DrawRectangle(Back,null,new Rect(0,0,w,h));dc.DrawLine(LinePen,new Point(0,h-.5),new Point(w,h-.5));
  if(players.Count==0){var t=T("No players loaded",11,Label);dc.DrawText(t,new Point(12,(h-t.Height)/2));return;}
  var (prev,next,chips,dividers,named)=Layout();DrawArrow(dc,prev,"",hover==Prev);DrawArrow(dc,next,"",hover==Next);
  foreach(var divider in dividers)dc.DrawLine(DividerPen,new Point(divider,9),new Point(divider,h-9));
  foreach(var (team,r) in named)
  {
   var (name,side)=captions[team];var top=T(name,11,CaptionInk(team),true);var low=T(side,10,Label);double Left(FormattedText t)=>team=='A'?r.Right-t.Width:r.X;
   if(side.Length==0)dc.DrawText(top,new Point(Left(top),Math.Round(r.Y+(r.Height-top.Height)/2)));else{dc.DrawText(top,new Point(Left(top),Math.Round(r.Y+r.Height*.28-top.Height/2)));dc.DrawText(low,new Point(Left(low),Math.Round(r.Y+r.Height*.74-low.Height/2)));}
  }
  foreach(var (i,r) in chips)DrawChip(dc,i,r);
 }
 static Brush CaptionInk(char team)=>B(TimelineInk.TeamColor(team));
 internal IReadOnlyList<(char Team,string Name,string Side,Rect Rect)> CaptionsForChecks()=>[..Layout().Captions.Select(c=>(c.Team,captions[c.Team].Name,captions[c.Team].Side,c.Rect))];
 internal int DividersForChecks=>Layout().Dividers.Count;
 void DrawArrow(DrawingContext dc,Rect r,string glyph,bool hot)
 {
  dc.DrawRoundedRectangle(hot?ArrowHover:Arrow,ChipPen,r,4,4);
  var g=new FormattedText(glyph,TimelineInk.Inv,FlowDirection.LeftToRight,TimelineInk.Icons,10,Text,VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(g,new Point(r.X+(r.Width-g.Width)/2,r.Y+(r.Height-g.Height)/2));
 }
 void DrawChip(DrawingContext dc,int i,Rect r)
 {
  var p=players[i];var sel=i==selected;var mid=r.Y+r.Height/2;var dim=hidden.Contains(i);if(dim)dc.PushOpacity(HiddenOpacity);try{DrawChipCore(dc,p,i,r,sel,mid);}finally{if(dim)dc.Pop();}
 }
 void DrawChipCore(DrawingContext dc,TimelinePlayer p,int i,Rect r,bool sel,double mid)
 {
  dc.DrawRoundedRectangle(sel?ChipSelected:i==hover?ChipHover:Chip,sel?SelectedPen:ChipPen,r,4,4);
  dc.PushClip(new RectangleGeometry(r,4,4));dc.DrawRectangle(B(p.ColorArgb),null,new Rect(r.X,r.Y,4,r.Height));dc.Pop();
  var agent=TimelineInk.Agent(p.Label);var tag=TimelineInk.Tag(p.Label);var x=r.X+11;
  if(r.Width>=CompactBelow)
  {
   // one line: [bar] Agent #guid ... [POV] K/D
   var kd=T(p.IsSceneActor&&p.Team=='?'?"POV":$"{p.Kills}/{p.Deaths}",11,sel?White:Text,sel);var right=r.Right-8-kd.Width;dc.DrawText(kd,new Point(right,Math.Round(mid-kd.Height/2)));var room=right-6;
   var name=AgentText(agent,12,sel,room-x);if(p.IsRecording){var bw=BadgeWidth();if(room-bw-4>=x+name.Width){Badge(dc,room-bw,mid);room-=bw+4;}}
   dc.DrawText(name,new Point(x,Math.Round(mid-name.Height/2)));x+=name.Width+5;
   if(tag.Length>0){var t=T(tag,10,Label);if(x+t.Width<=room){dc.DrawText(t,new Point(x,Math.Round(mid-t.Height/2)+1));x+=t.Width+4;}}
   if(p.CodenameOnly){var c=T("codename",9,Label);if(x+c.Width<=room)dc.DrawText(c,new Point(x,Math.Round(mid-c.Height/2)+1));}
  }
  else
  {
   // narrow chips: Agent [POV] on top, #guid and K/D below
   var top=r.Y+r.Height*.32;var bottom=r.Y+r.Height*.73;var right=r.Right-6;var name=AgentText(agent,11.5,sel,right-x);
   if(p.IsRecording){var bw=BadgeWidth();if(right-bw-3>=x+name.Width){Badge(dc,right-bw,top);}}
   dc.DrawText(name,new Point(x,Math.Round(top-name.Height/2)));
   if(p.CodenameOnly&&!p.IsRecording){var c=T("codename",9,Label);if(x+name.Width+4+c.Width<=right)dc.DrawText(c,new Point(x+name.Width+4,Math.Round(top-c.Height/2)+1));}
   var kd=T(p.IsSceneActor&&p.Team=='?'?"POV":$"{p.Kills}/{p.Deaths}",10,sel?White:Text,sel);dc.DrawText(kd,new Point(right-kd.Width,Math.Round(bottom-kd.Height/2)));
   if(tag.Length>0){var t=T(tag,9.5,Label);if(x+t.Width+4<=right-kd.Width)dc.DrawText(t,new Point(x,Math.Round(bottom-t.Height/2)));}
  }
 }
 const double CompactBelow=128;
 FormattedText AgentText(string s,double size,bool bold,double max)=>new(s,TimelineInk.Inv,FlowDirection.LeftToRight,bold?TimelineInk.UiBold:TimelineInk.Ui,size,bold?White:Text,VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(8,max),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
 double BadgeWidth()=>T("POV",8.5,KeycapInk,true).Width+8;
 void Badge(DrawingContext dc,double x,double mid){var b=T("POV",8.5,KeycapInk,true);dc.DrawRoundedRectangle(Keycap,null,new Rect(x,Math.Round(mid-6),b.Width+8,12),3,3);dc.DrawText(b,new Point(x+4,Math.Round(mid-b.Height/2)));}
 string? Describe(int hit)=>hit switch
 {
  Prev=>"Previous player",Next=>"Next player",None=>null,
  _ when players[hit].IsSceneActor&&players[hit].Team is 'A' or 'B'=>$"{players[hit].Label}{(players[hit].IsRecording?" · POV actor":" · sandbox bot")}\nK/D {players[hit].Kills}/{players[hit].Deaths} (this clip)\nAgent: {players[hit].Codename}",
  _ when players[hit].IsSceneActor=>$"{players[hit].Label} · actor POV\n{players[hit].Codename}",
  _=>$"{players[hit].Label}{(players[hit].IsRecording?" · recording player (POV)":"")}{(hidden.Contains(hit)?" · hidden (right-click to show)":"")}\nK/D {players[hit].Kills}/{players[hit].Deaths} (whole match)\n{TimelineInk.AgentNote(players[hit])}\n{TimelineInk.TeamNote(players[hit])}\nPerson names are not decoded"
 };
 Point Pos(MouseEventArgs e)=>PointerForChecks?.Invoke()??e.GetPosition(this);
 protected override void OnMouseMove(MouseEventArgs e)
 {
  var hit=HitAt(Pos(e));Cursor=hit==None?Cursors.Arrow:Cursors.Hand;if(hit==hover)return;hover=hit;HoverText=Describe(hit);
  tip.Content=HoverText;ToolTipService.SetIsEnabled(this,HoverText is not null);InvalidateVisual();
 }
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(hover==None)return;hover=None;HoverText=null;ToolTipService.SetIsEnabled(this,false);InvalidateVisual();}
 protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){var hit=HitAt(Pos(e));if(hit<0)return;e.Handled=true;OpenMenu(hit);}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){pressed=HitAt(Pos(e));if(pressed==None)return;CaptureMouse();e.Handled=true;}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
 {
  var hit=HitAt(Pos(e));var was=pressed;pressed=None;if(IsMouseCaptured)ReleaseMouseCapture();if(was==None||hit!=was)return;e.Handled=true;
  if(hit==Prev)Cycle(-1);else if(hit==Next)Cycle(1);else Select(hit);
 }
}
