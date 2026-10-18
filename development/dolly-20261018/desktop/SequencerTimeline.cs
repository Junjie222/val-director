using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantMvm;

// Timeline data fed by the app (from MatchData). Player/OtherPlayer are indexes into the TimelinePlayer list (-1 = none/world).
// Kill: Player = killer, OtherPlayer = victim. Death: Player = victim, OtherPlayer = killer (a Death that repeats a Kill is drawn once).
// Label is the detail line shown on hover (e.g. "Sheriff · headshot"); the "Reyna › Jett" text is built from the player labels.
// ColorArgb is drawn as the team colour. IsRecording (optional) puts a POV badge on the recording player. AgentInferred / TeamInferred
// (optional, default inferred) say whether the label's agent and team are recorded; Codename is the recorded agent codename. A player whose
// label is the bare codename (no display name known) is CodenameOnly. Labels that carry TimelineInk.InferredFlag keep it as a flag.
sealed record TimelineRound(int Number,long StartMs,long EndMs);
sealed record TimelinePlayer(string Label,uint ColorArgb,char Team,int Kills,int Deaths,IReadOnlyList<(long Start,long End)> Alive,bool IsRecording=false,bool AgentInferred=true,bool TeamInferred=true,string Codename="")
{public bool CodenameOnly=>!AgentInferred&&Codename.Length>0&&TimelineInk.Agent(Label)==Codename;}
sealed record TimelineMarker(long TimeMs,int Player,int OtherPlayer,MatchEventKind Kind,string Label);
sealed record TimelineBand(long StartMs,long EndMs,PovKind Kind);

// Shared ink for the timeline and the players strip (same palette as the original Sequencer timeline).
static class TimelineInk
{
 public static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
 public static readonly Typeface Ui=new("Segoe UI"),UiBold=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),Icons=new("Segoe MDL2 Assets");
 static readonly Dictionary<uint,Brush> brushes=[];static readonly Dictionary<(uint,double,bool),Pen> pens=[];
 public static Brush B(uint argb){if(brushes.TryGetValue(argb,out var b))return b;b=new SolidColorBrush(Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb));b.Freeze();if(brushes.Count<4096)brushes[argb]=b;return b;}
 public static Pen P(uint argb,double thickness,bool round=false){if(pens.TryGetValue((argb,thickness,round),out var p))return p;p=new Pen(B(argb),thickness);if(round){p.StartLineCap=p.EndLineCap=PenLineCap.Round;}p.Freeze();if(pens.Count<4096)pens[(argb,thickness,round)]=p;return p;}
 public static uint Alpha(uint argb,byte a)=>(argb&0x00FFFFFFu)|((uint)a<<24);
 // team colours for TimelinePlayer.ColorArgb (kill ticks, header bars, chips); per-player tag colours stay with the 3D overlay
 public const uint TeamA=0xFFE0565B,TeamB=0xFF3CB4A8,NoTeam=0xFF9A9A9A;public static uint TeamColor(char team)=>team=='A'?TeamA:team=='B'?TeamB:NoTeam;
 // "Reyna · A · #1306" -> "Reyna"; "Reyna (A, #1306)" -> "Reyna".
 public static string Agent(string label){var s=label;foreach(var sep in new[]{" · "," (",", "," #"}){var i=s.IndexOf(sep,StringComparison.Ordinal);if(i>0)s=s[..i];}return s.Trim();}
 public static string Tag(string label){var i=label.LastIndexOf('#');if(i<0)return "";var j=i+1;while(j<label.Length&&char.IsDigit(label[j]))j++;return j>i+1?label[i..j]:"";}
 public static string Clock(long ms,bool millis=true){var neg=ms<0;ms=Math.Abs(ms);var s=millis?string.Create(Inv,$"{ms/60000}:{ms/1000%60:00}.{ms%1000:000}"):string.Create(Inv,$"{ms/60000}:{ms/1000%60:00}");return neg?"-"+s:s;}
 public static string Sec(long ms)=>(ms/1000d).ToString("0.000",Inv)+" s";
 // Team A first, then everyone else; stable inside a team.
 public static int[] TeamOrder(IReadOnlyList<TimelinePlayer> players)=>[..Enumerable.Range(0,players.Count).OrderBy(i=>players[i].Team=='A'?0:1)];
 // recorded vs inferred, for hover text: agent display names come from codename knowledge, teams are not recorded, names never decoded
 public const string InferredFlag="[agent names inferred]";
 public static (string Text,bool Inferred) SplitFlag(string label){var i=label.IndexOf(InferredFlag,StringComparison.Ordinal);return i<0?(label,false):((label[..i]+label[(i+InferredFlag.Length)..]).Trim(),true);}
 public static string AgentNote(TimelinePlayer p){var a=Agent(p.Label);return p.CodenameOnly?$"{a}: recorded agent codename; display name unknown offline":p.AgentInferred?(p.Codename.Length>0&&p.Codename!=a?$"{a}: display name inferred from agent codename {p.Codename}":$"{a}: agent name inferred"):$"{a}: agent name recorded";}
 public static string TeamNote(TimelinePlayer p)=>p.TeamInferred?$"Team {p.Team}: inferred, not recorded":$"Team {p.Team}: recorded";
 public static string? Basis(IEnumerable<TimelinePlayer> who,bool labelInferred=false)
 {
  var list=who.ToList();var agent=labelInferred||list.Any(p=>p.AgentInferred);var team=list.Any(p=>p.TeamInferred);var parts=new List<string>();
  if(agent||team)parts.Add(agent&&team?"Agent names and teams inferred":agent?"Agent names inferred":"Teams inferred");
  parts.AddRange(list.Where(p=>p.CodenameOnly).Select(p=>$"{Agent(p.Label)} = codename, display name unknown").Distinct());return parts.Count==0?null:string.Join(" · ",parts);
 }
 public static StreamGeometry Poly(params Point[] points){var g=new StreamGeometry();using(var ctx=g.Open()){ctx.BeginFigure(points[0],true,true);for(var i=1;i<points.Length;i++)ctx.LineTo(points[i],true,false);}g.Freeze();return g;}
}

// UE Sequencer-style timeline over the whole match. Rows under the ruler: Rounds (R1–R9 bands, spike plant/defuse glyphs), Kills (every
// kill coloured by the killer's team; the selected player's kills ▲ and deaths ✕ emphasised and labelled), one row per player when
// PlayersExpanded (team bar, agent, K/D; alive bars and markers), Player-camera coverage (POV + weapon solid, camera only hatched, none
// empty) and shot-camera keys. Left-drag on empty track scrubs; drag a key to retime it; right-drag pans (middle stays free for AddKey);
// right-click a key for its menu; wheel zooms around the cursor; double-click fits. The playhead, key-drag ghost and hover card are on an
// overlay visual, so moving the playhead during playback does not redraw the tracks.
sealed class SequencerTimeline : FrameworkElement
{
 public const double HeaderWidth=168,RulerHeight=26,RowHeight=28,RoundsHeight=24,KillsHeight=40,PlayerHeight=20,CoverageHeight=32,BottomPad=8;
 enum Lane{Rounds,Kills,Player,Coverage,Keys}
 readonly record struct Row(Lane Kind,double Top,double Height,int Player);
 readonly record struct KillMark(TimelineMarker Marker,int Killer,int Victim);
 enum Gesture{None,Scrub,PendingKey,DragKey,PendingMarker,Pan}
 sealed record HoverCard(Point At,string[] Lines);
 public long Min {get;private set;}public long Max {get;private set;}=1;
 public double ViewStart {get;private set;}public double ViewEnd {get;private set;}=1;
 long playhead;public long Playhead{get=>playhead;set{if(playhead==value)return;playhead=value;RenderOverlay();}}
 IReadOnlyList<TimelineRound> rounds=[];IReadOnlyList<TimelinePlayer> players=[];KillMark[] kills=[];TimelineMarker[] spikes=[],ultimates=[];int selectedPlayer=-1;
 IReadOnlyList<TimelineBand> bands=[];string? coverageLabel;IReadOnlyList<CameraKey> keys=[];int selected=-1;string? cameraLabel;(long Start,long End)? editable;
 bool playersExpanded;
 public bool PlayersExpanded{get=>playersExpanded;set{if(playersExpanded==value)return;playersExpanded=value;hover=null;InvalidateMeasure();InvalidateVisual();PlayersExpandedChanged?.Invoke(value);}}
 public int SelectedPlayer{get=>selectedPlayer;set{if(selectedPlayer==value)return;selectedPlayer=value;InvalidateVisual();}}
 public event Action<long>? Scrub;public event Action<int>? KeyClicked,KeyContext,PlayerSelected;public event Action<int,long>? KeyMoved;
 public event Action<TimelineMarker>? MarkerClicked;public event Action<bool>? PlayersExpandedChanged;
 static Brush B(uint argb)=>TimelineInk.B(argb);
 static Pen P(Brush brush,double thickness,DashStyle? dash=null){var p=new Pen(brush,thickness);if(dash is not null)p.DashStyle=dash;p.Freeze();return p;}
 static readonly Brush Back=B(0xFF161616),HeaderBack=B(0xFF1E1E1E),RulerBack=B(0xFF232323),RowAlt=B(0xFF1A1A1A),Tick=B(0xFF3A3A3A),Label=B(0xFF8C8C8C),Text=B(0xFFD4D4D4),
  Segment=B(0xFF24507E),SegmentEdge=B(0xFF3A78B8),KeyFill=B(0xFFF0A330),KeySelected=B(0xFFFFFFFF),CutFill=B(0xFFE05A4A),PlayheadFill=B(0xFFE8622C),Range=B(0x40F0A330),Gap=B(0xFF101010),Dim=B(0x66000000),
  RoundOdd=B(0xFF2B2B2B),RoundEven=B(0xFF242424),Plant=B(0xFFE8B84A),Defused=B(0xFF4CC38A),Card=B(0xF41F1F1F),SelectedRow=B(0xFF1C2734),Keycap=B(0xFFA2ADB4),KeycapInk=B(0xFF12161A),HatchLabelBack=B(0xD8121A24),Hatch=MakeHatch();
 static readonly Pen TickPen=P(Tick,1),PlayheadPen=P(PlayheadFill,1.5),KeyPen=P(B(0xFF101010),1),SelectedPen=P(B(0xFFFFFFFF),1.5),RowLine=P(B(0xFF101010),1),GridPen=P(B(0x18FFFFFF),1),
  SegmentPen=P(SegmentEdge,1),HatchPen=P(B(0xFF2D5A8A),1),RoundPen=P(B(0xFF383838),1),InkPen=P(B(0xFF0C0C0C),1.2),CardPen=P(B(0xFF3E3E3E),1),GhostPen=P(KeyFill,1,DashStyles.Dash),LegendPen=P(B(0xFF4A4A4A),1),TeamSplit=P(B(0xFF3A3A3A),1);
 static Brush MakeHatch()
 {
  var d=new DrawingGroup();d.Children.Add(new GeometryDrawing(B(0xFF15212E),null,new RectangleGeometry(new Rect(0,0,6,6))));var pen=P(B(0xFF2F5C8C),1.6);
  d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(-1,7),new Point(7,-1))));d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(-1,1),new Point(1,-1))));d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(5,7),new Point(7,5))));
  var b=new DrawingBrush(d){TileMode=TileMode.Tile,Viewport=new Rect(0,0,6,6),ViewportUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,6,6),ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill};b.Freeze();return b;
 }
 readonly DrawingVisual overlay=new();readonly Dictionary<(string,double,Brush,bool,double,double),FormattedText> texts=[];
 internal void ScrubForChecks(long ms)=>Scrub?.Invoke(ms);
 internal Func<Point>? PointerForChecks;internal int RenderCount {get;private set;}internal List<string> LabelsDrawn {get;}=[];internal string? HoverText=>hover is null?null:string.Join("\n",hover.Lines);internal string? KillsCaptionForChecks {get;private set;}
 internal double XForChecks(double ms)=>X(ms);internal double MsForChecks(double x)=>Ms(x);internal double TrackWidthForChecks=>Width2;internal int KillMarksForChecks=>kills.Length;
 internal (double Top,double Height)? LaneForChecks(string lane,int player=-1){var kind=Enum.Parse<Lane>(lane);foreach(var r in Rows())if(r.Kind==kind&&(kind!=Lane.Player||r.Player==player))return(r.Top,r.Height);return null;}
 internal (double Start,double End) FitViewForChecks(double start,double end)=>FitView(start,end);
 public SequencerTimeline(){ClipToBounds=true;Focusable=false;Cursor=Cursors.Arrow;AddVisualChild(overlay);}
 protected override int VisualChildrenCount=>1;
 protected override Visual GetVisualChild(int index)=>index==0?overlay:throw new ArgumentOutOfRangeException(nameof(index));
 public void SetRange(long min,long max,bool fit){var same=Min==min&&Max==Math.Max(min+1,max);Min=min;Max=Math.Max(min+1,max);if(fit||ViewStart<Min||ViewEnd>Max||ViewEnd<=ViewStart)Fit(Min,Max);else if(!same)InvalidateVisual();}
 public void SetMatch(IReadOnlyList<TimelineRound> matchRounds,IReadOnlyList<TimelinePlayer> matchPlayers,IReadOnlyList<TimelineMarker> markers,int selectedPlayer)
 {
  rounds=[..matchRounds.OrderBy(r=>r.StartMs)];players=matchPlayers;this.selectedPlayer=selectedPlayer;
  dupAgents=[..matchPlayers.GroupBy(p=>TimelineInk.Agent(p.Label)).Where(g=>g.Count()>1).Select(g=>g.Key)];
  var list=markers.Where(m=>m.Kind==MatchEventKind.Kill).Select(m=>new KillMark(m,m.Player,m.OtherPlayer)).ToList();
  foreach(var m in markers)if(m.Kind==MatchEventKind.Death&&!list.Any(k=>k.Killer==m.OtherPlayer&&k.Victim==m.Player&&Math.Abs(k.Marker.TimeMs-m.TimeMs)<=250))list.Add(new(m,m.OtherPlayer,m.Player));
  kills=[..list.OrderBy(k=>k.Marker.TimeMs)];spikes=[..markers.Where(m=>m.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse).OrderBy(m=>m.TimeMs)];
  ultimates=[..markers.Where(m=>m.Kind==MatchEventKind.Ultimate).OrderBy(m=>m.TimeMs)];hover=null;InvalidateMeasure();InvalidateVisual();
 }
 public void SetCoverage(IReadOnlyList<TimelineBand> coverage,string label){bands=[..coverage.OrderBy(b=>b.StartMs)];coverageLabel=label;InvalidateMeasure();InvalidateVisual();}
 // SetKeys/SetTracks may be called every frame: a call whose keys (id, time, cut, FOV), label, selection and range are unchanged does not
 // re-render the tracks (the keys list is often the same instance mutated in place, so contents are compared, not references).
 public void SetKeys(IReadOnlyList<CameraKey> cameraKeys,string? label,int selectedKey)=>ApplyKeys(cameraKeys,label,selectedKey,null);
 (string Id,long TimeMs,bool Cut,double Fov)[] keySig=[];
 void ApplyKeys(IReadOnlyList<CameraKey> cameraKeys,string? label,int selectedKey,(long Start,long End)? range)
 {
  var sig=cameraKeys.Select(k=>(k.Id,k.TimeMs,k.Cut,k.Fov)).ToArray();keys=cameraKeys;
  if(sig.SequenceEqual(keySig)&&label==cameraLabel&&selectedKey==selected&&range==editable)return;
  keySig=sig;cameraLabel=label;selected=selectedKey;editable=range;
  // a key list that changes mid-gesture (AddKey, delete, undo while dragging) keeps following the pressed key by id; gone -> no event
  if(gestureKey is not null){var i=GestureKey();if(i>=0)gestureIndex=i;else if(gesture==Gesture.Pan){gestureIndex=-1;gestureKey=null;}else EndGesture();}
  InvalidateMeasure();InvalidateVisual();
 }
 // index of the pressed/dragged key in the current list (the list may be the caller's, mutated in place), or -1 when it is gone
 int GestureKey(){if(gestureKey is null)return -1;if(gestureIndex>=0&&gestureIndex<keys.Count&&keys[gestureIndex].Id==gestureKey)return gestureIndex;for(var i=0;i<keys.Count;i++)if(keys[i].Id==gestureKey)return i;return -1;}
 // Pre-dolly API (replay windows + one shot): windows become "POV + weapon" coverage. Kept so the old window compiles until integration.
 public void SetTracks(IReadOnlyList<ReplaySegment> windows,IReadOnlyList<CameraKey> cameraKeys,string? cameraTrack,int selectedKey,(long,long)? editableRange)
 {
  TimelineBand[] next=[..windows.Select(w=>new TimelineBand(w.StartMs,w.EndMs,PovKind.CameraAndWeapon))];var label=windows.Count>0?"Replay data":null;
  if(!next.SequenceEqual(bands)||label!=coverageLabel){bands=next;coverageLabel=label;InvalidateMeasure();InvalidateVisual();}ApplyKeys(cameraKeys,cameraTrack,selectedKey,editableRange);
 }
 public void Fit(double start,double end){(ViewStart,ViewEnd)=FitView(start,end);InvalidateVisual();}
 (double Start,double End) FitView(double start,double end)
 {
  if(Max-Min<=100)return(Min,Max);var pad=Math.Max(50,(end-start)*.03);var a=Math.Max(Min,start-pad);var b=Math.Min(Max,end+pad);
  if(b-a<100){a=Math.Max(Min,Math.Min(start-50,Max-100));b=a+100;}return(a,b);
 }
 double Width2=>Math.Max(10,ActualWidth-HeaderWidth-10);
 double X(double ms)=>HeaderWidth+(ms-ViewStart)/(ViewEnd-ViewStart)*Width2;
 double Ms(double x)=>ViewStart+(x-HeaderWidth)/Width2*(ViewEnd-ViewStart);
 long Clamp(double ms)=>(long)Math.Round(Math.Clamp(ms,Min,Max));
 List<Row> Rows()
 {
  var list=new List<Row>();var y=RulerHeight;void Add(Lane kind,double height,int player=-1){list.Add(new(kind,y,height,player));y+=height;}
  if(rounds.Count>0||spikes.Length>0)Add(Lane.Rounds,RoundsHeight);
  if(players.Count>0||kills.Length>0){Add(Lane.Kills,KillsHeight);if(playersExpanded)foreach(var i in TimelineInk.TeamOrder(players))Add(Lane.Player,PlayerHeight,i);}
  if(!string.IsNullOrEmpty(coverageLabel))Add(Lane.Coverage,CoverageHeight);
  if(cameraLabel is not null)Add(Lane.Keys,RowHeight);
  return list;
 }
 Row? RowAt(double y){foreach(var r in Rows())if(y>=r.Top&&y<r.Top+r.Height)return r;return null;}
 protected override Size MeasureOverride(Size available){var rows=Rows();var h=rows.Count==0?RulerHeight+RowHeight:rows[^1].Top+rows[^1].Height;return new(double.IsInfinity(available.Width)?400:available.Width,h+BottomPad);}
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){texts.Clear();base.OnDpiChanged(oldDpi,newDpi);}
 FormattedText T(string s,double size,Brush brush,bool bold=false,double maxWidth=0)
 {
  var dip=VisualTreeHelper.GetDpi(this).PixelsPerDip;var key=(s,size,brush,bold,maxWidth,dip);if(texts.TryGetValue(key,out var t))return t;if(texts.Count>2000)texts.Clear();
  t=new FormattedText(s,TimelineInk.Inv,FlowDirection.LeftToRight,bold?TimelineInk.UiBold:TimelineInk.Ui,size,brush,dip);
  if(maxWidth>0){t.MaxTextWidth=maxWidth;t.MaxLineCount=1;t.Trimming=TextTrimming.CharacterEllipsis;}texts[key]=t;return t;
 }
 FormattedText Icon(string glyph,double size,Brush brush)=>new(glyph,TimelineInk.Inv,FlowDirection.LeftToRight,TimelineInk.Icons,size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip);
 void Mid(DrawingContext dc,FormattedText t,double x,double midY)=>dc.DrawText(t,new Point(x,Math.Round(midY-t.Height/2)));
 string PlayerName(int i)=>i>=0&&i<players.Count?players[i].Label:"World / unknown";
 // short on-track name: the agent, plus "#guid" (or the team) when two players share the agent (two Reynas, two Gekkos)
 string Short(int i){if(i<0||i>=players.Count)return "World";var a=TimelineInk.Agent(players[i].Label);if(!dupAgents.Contains(a))return a;var tag=TimelineInk.Tag(players[i].Label);return tag.Length>0?$"{a} {tag}":$"{a} {players[i].Team}";}
 HashSet<string> dupAgents=[];
 uint PlayerArgb(int i)=>i>=0&&i<players.Count?players[i].ColorArgb:0xFF9A9A9Au;
 string RoundSuffix(long ms){var r=rounds.FirstOrDefault(r=>r.StartMs<=ms&&ms<=r.EndMs);return r is null?"":$"  ·  R{r.Number}";}
 static void Diamond(DrawingContext dc,double x,double y,double r,Brush fill,Pen pen)=>dc.DrawGeometry(fill,pen,TimelineInk.Poly(new(x,y-r),new(x+r,y),new(x,y+r),new(x-r,y)));
 static void Triangle(DrawingContext dc,double x,double y,double half,double height,Brush fill,Pen pen)=>dc.DrawGeometry(fill,pen,TimelineInk.Poly(new(x,y-height/2),new(x+half,y+height/2),new(x-half,y+height/2)));
 static void Cross(DrawingContext dc,double x,double y,double r,uint argb,double thickness){var ink=TimelineInk.P(0xFF0C0C0C,thickness+2.2,true);var pen=TimelineInk.P(argb,thickness,true);dc.DrawLine(ink,new(x-r,y-r),new(x+r,y+r));dc.DrawLine(ink,new(x-r,y+r),new(x+r,y-r));dc.DrawLine(pen,new(x-r,y-r),new(x+r,y+r));dc.DrawLine(pen,new(x-r,y+r),new(x+r,y-r));}
 static void Spike(DrawingContext dc,double x,double y,double s){dc.DrawGeometry(Plant,InkPen,TimelineInk.Poly(new(x,y-7*s),new(x+3.6*s,y+1*s),new(x,y+6*s),new(x-3.6*s,y+1*s)));}
 static void DefuseMark(DrawingContext dc,double x,double y,double s){dc.DrawEllipse(Defused,InkPen,new(x,y),5.5*s,5.5*s);var pen=TimelineInk.P(0xFF0C1A12,1.6*s,true);dc.DrawLine(pen,new(x-2.6*s,y+.2*s),new(x-.7*s,y+2.2*s));dc.DrawLine(pen,new(x-.7*s,y+2.2*s),new(x+2.8*s,y-2.3*s));}
 protected override void OnRender(DrawingContext dc)
 {
  RenderCount++;var w=ActualWidth;var h=ActualHeight;var rows=Rows();LabelsDrawn.Clear();
  dc.DrawRectangle(Back,null,new Rect(0,0,w,h));dc.DrawRectangle(RulerBack,null,new Rect(0,0,w,RulerHeight));dc.DrawRectangle(HeaderBack,null,new Rect(0,0,HeaderWidth,h));
  for(var r=0;r<rows.Count;r++)
  {
   var row=rows[r];if(row.Kind==Lane.Player&&row.Player==selectedPlayer)dc.DrawRectangle(SelectedRow,null,new Rect(0,row.Top,w,row.Height));else if(r%2==1)dc.DrawRectangle(RowAlt,null,new Rect(HeaderWidth,row.Top,Math.Max(0,w-HeaderWidth),row.Height));
   dc.DrawLine(RowLine,new(0,row.Top+row.Height),new(w,row.Top+row.Height));
   if(row.Kind==Lane.Player&&r>0&&rows[r-1].Kind==Lane.Player&&players[rows[r-1].Player].Team!=players[row.Player].Team)dc.DrawLine(TeamSplit,new(0,row.Top+.5),new(w,row.Top+.5));
   DrawHeader(dc,row);
  }
  dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,0,Math.Max(0,w-HeaderWidth),h)));
  foreach(var row in rows)switch(row.Kind){case Lane.Rounds:DrawRounds(dc,row,w);break;case Lane.Kills:DrawKills(dc,row,w);break;case Lane.Player:DrawPlayer(dc,row,w);break;case Lane.Coverage:DrawCoverage(dc,row,w);break;case Lane.Keys:DrawKeys(dc,row,w);break;}
  // ruler ticks (seconds when zoomed in, m:ss across the match)
  var span=ViewEnd-ViewStart;double[] steps=[10,20,50,100,200,500,1000,2000,5000,10000,15000,30000,60000,120000,300000,600000];var step=steps.FirstOrDefault(s=>s/span*Width2>=80,600000);
  for(var t=Math.Ceiling(ViewStart/step)*step;t<=ViewEnd;t+=step)
  {
   var x=X(t);dc.DrawLine(TickPen,new Point(x,RulerHeight-9),new Point(x,RulerHeight));dc.DrawLine(GridPen,new Point(x,RulerHeight),new Point(x,h));
   var label=step>=10000?TimelineInk.Clock((long)t,false):step>=1000?(t/1000).ToString("0.#",TimelineInk.Inv)+" s":(t/1000).ToString(step>=100?"0.0":"0.00",TimelineInk.Inv);dc.DrawText(T(label,10.5,Label),new Point(x+3,4));
   for(var m=1;m<5;m++){var xm=X(t+step*m/5);if(xm<w)dc.DrawLine(TickPen,new Point(xm,RulerHeight-4),new Point(xm,RulerHeight));}
  }
  dc.Pop();RenderOverlay();
 }
 void DrawHeader(DrawingContext dc,Row row)
 {
  var mid=row.Top+row.Height/2;
  switch(row.Kind)
  {
   case Lane.Rounds:Mid(dc,Icon("",11,Label),10,mid);Mid(dc,T("Rounds",12,Text),30,mid);if(rounds.Count>0)Mid(dc,T($"R1–R{rounds[^1].Number}",10.5,Label),HeaderWidth-8-T($"R1–R{rounds[^1].Number}",10.5,Label).Width,mid);break;
   case Lane.Kills:
   {
    // always-visible honesty caption under the title when any label's agent or team is inferred
    var anyAgent=players.Any(p=>p.AgentInferred);var anyTeam=players.Any(p=>p.TeamInferred);var caption=anyAgent&&anyTeam?"agents & teams inferred":anyAgent?"agent names inferred":anyTeam?"teams inferred":null;
    var top=caption is null?mid:row.Top+15;KillsCaptionForChecks=caption;
    Mid(dc,Icon(playersExpanded?"":"",9,players.Count>0?Text:Tick),11,top);Mid(dc,T("Kills",12,Text),30,top);
    if(selectedPlayer>=0&&selectedPlayer<players.Count){var p=players[selectedPlayer];var kd=T($"{Short(selectedPlayer)}  {p.Kills}/{p.Deaths}",10.5,Label,false,HeaderWidth-72);Mid(dc,kd,HeaderWidth-8-kd.Width,top);}
    if(caption is not null)Mid(dc,T(caption,9,Label,false,HeaderWidth-38),30,row.Top+30);
    break;
   }
   case Lane.Player:
   {
    var p=players[row.Player];var sel=row.Player==selectedPlayer;dc.DrawRectangle(B(p.ColorArgb),null,new Rect(0,row.Top+2,3,row.Height-4));
    var kd=T($"{p.Kills}/{p.Deaths}",10.5,sel?Text:Label);var right=HeaderWidth-8-kd.Width;Mid(dc,kd,right,mid);
    var name=T(TimelineInk.Agent(p.Label),11,sel?KeySelected:Text,sel,right-40);var x=12.0;Mid(dc,name,x,mid);x+=name.Width+4;
    var tag=TimelineInk.Tag(p.Label);if(tag.Length>0){var t=T(tag,10,Label);if(x+t.Width<right-(p.IsRecording?30:4)){Mid(dc,t,x,mid);x+=t.Width+4;}}
    if(p.CodenameOnly){var c=T("codename",9,Label);if(x+c.Width<right-(p.IsRecording?30:4)){Mid(dc,c,x,mid);x+=c.Width+4;}}
    if(p.IsRecording)Badge(dc,x,mid);
    break;
   }
   case Lane.Coverage:
   {
    Mid(dc,Icon("",11,Label),10,row.Top+10);Mid(dc,T(coverageLabel??"",12,Text,false,HeaderWidth-36),30,row.Top+10);
    var y=row.Top+24;var x=30.0;void Swatch(Brush? fill,Pen pen,string word){dc.DrawRoundedRectangle(fill,pen,new Rect(x,y-3,10,6),1,1);x+=12;var t=T(word,9,Label);Mid(dc,t,x,y);x+=t.Width+6;}
    Swatch(Segment,SegmentPen,"weapon");Swatch(Hatch,HatchPen,"camera");Swatch(Gap,LegendPen,"none");
    break;
   }
   case Lane.Keys:
   {
    Mid(dc,Icon("",11,Label),10,mid);var n=T(keys.Count==1?"1 key":$"{keys.Count} keys",10.5,Label);Mid(dc,n,HeaderWidth-8-n.Width,mid);Mid(dc,T(cameraLabel??"",12,Text,false,HeaderWidth-44-n.Width),30,mid);
    break;
   }
  }
 }
 void Badge(DrawingContext dc,double x,double mid){var t=T("POV",8.5,KeycapInk,true);var r=new Rect(x,Math.Round(mid-6),t.Width+8,12);dc.DrawRoundedRectangle(Keycap,null,r,3,3);dc.DrawText(t,new Point(x+4,Math.Round(mid-t.Height/2)));}
 void DrawRounds(DrawingContext dc,Row row,double w)
 {
  var y=row.Top+4;var hh=row.Height-8;
  foreach(var r in rounds)
  {
   var x0=X(r.StartMs);var x1=X(r.EndMs);if(x1<HeaderWidth||x0>w)continue;dc.DrawRoundedRectangle(r.Number%2==1?RoundOdd:RoundEven,RoundPen,new Rect(x0,y,Math.Max(1,x1-x0),hh),2,2);
   var t=T($"R{r.Number}",10.5,Text,true);var lx=Math.Max(x0,HeaderWidth)+5;if(lx+t.Width+3<x1)Mid(dc,t,lx,y+hh/2);
  }
  foreach(var m in spikes){var x=X(m.TimeMs);if(x<HeaderWidth-8||x>w+8)continue;if(m.Kind==MatchEventKind.SpikePlant)Spike(dc,x,row.Top+row.Height/2,1);else DefuseMark(dc,x,row.Top+row.Height/2,1);}
 }
 const double AllLabelsSpanMs=200000;
 int Emphasis(in KillMark k)=>selectedPlayer<0?0:k.Killer==selectedPlayer?1:k.Victim==selectedPlayer?2:0;
 void DrawKills(DrawingContext dc,Row row,double w)
 {
  var top=row.Top;var gy=top+24;var bottom=top+row.Height-4;var plainAlpha=(byte)(selectedPlayer<0?0xE0:0x9A);
  foreach(var k in kills){if(Emphasis(k)!=0)continue;var x=X(k.Marker.TimeMs);if(x<HeaderWidth-4||x>w+4)continue;dc.DrawLine(TimelineInk.P(TimelineInk.Alpha(PlayerArgb(k.Killer),plainAlpha),1.6,true),new Point(x,top+19),new Point(x,bottom));}
  foreach(var k in kills)
  {
   var e=Emphasis(k);if(e==0)continue;var x=X(k.Marker.TimeMs);if(x<HeaderWidth-8||x>w+8)continue;var argb=PlayerArgb(k.Killer);
   dc.DrawLine(TimelineInk.P(argb,2,true),new Point(x,gy+5),new Point(x,bottom));
   if(e==1)Triangle(dc,x,gy,5.5,9,B(argb),InkPen);else Cross(dc,x,gy,3.8,argb,2.1);
  }
  // labels: the selected player's events first, then everyone's when the view spans AllLabelsSpanMs (3:20) or less
  var placed=new List<(double L,double R)>();
  bool Place(double x,FormattedText t){var l=Math.Clamp(x-t.Width/2,HeaderWidth+2,Math.Max(HeaderWidth+2,w-12-t.Width));var r=l+t.Width;if(placed.Any(q=>l<q.R+8&&r>q.L-8))return false;placed.Add((l,r));dc.DrawText(t,new Point(l,top+2));return true;}
  foreach(var k in kills){var e=Emphasis(k);if(e==0)continue;var x=X(k.Marker.TimeMs);if(x<HeaderWidth||x>w)continue;var s=$"{Short(k.Killer)} › {Short(k.Victim)}";if(Place(x,T(s,10.5,e==1?Text:B(0xFFB4B4B4))))LabelsDrawn.Add(s);}
  if(ViewEnd-ViewStart<=AllLabelsSpanMs)foreach(var k in kills){if(Emphasis(k)!=0)continue;var x=X(k.Marker.TimeMs);if(x<HeaderWidth||x>w)continue;var s=$"{Short(k.Killer)} › {Short(k.Victim)}";if(Place(x,T(s,10,Label)))LabelsDrawn.Add(s);}
 }
 void DrawPlayer(DrawingContext dc,Row row,double w)
 {
  var i=row.Player;var p=players[i];var cy=row.Top+row.Height/2;var fill=B(TimelineInk.Alpha(p.ColorArgb,i==selectedPlayer?(byte)0x8C:(byte)0x5C));
  foreach(var (s,e) in p.Alive){var x0=X(s);var x1=X(e);if(x1<HeaderWidth||x0>w)continue;dc.DrawRoundedRectangle(fill,null,new Rect(x0,cy-2.5,Math.Max(1.5,x1-x0),5),2,2);}
  foreach(var m in spikes)if(m.Player==i){var x=X(m.TimeMs);if(x>=HeaderWidth-6&&x<=w+6){if(m.Kind==MatchEventKind.SpikePlant)Spike(dc,x,cy,.62);else DefuseMark(dc,x,cy,.62);}}
  foreach(var m in ultimates)if(m.Player==i){var x=X(m.TimeMs);if(x>=HeaderWidth-6&&x<=w+6)Diamond(dc,x,cy,4,B(0xFF161616),TimelineInk.P(p.ColorArgb,1.5));}
  foreach(var k in kills)
  {
   if(k.Killer!=i&&k.Victim!=i)continue;var x=X(k.Marker.TimeMs);if(x<HeaderWidth-6||x>w+6)continue;
   if(k.Victim==i)Cross(dc,x,cy,3,PlayerArgb(k.Killer),1.7);else Triangle(dc,x,cy,4,7,B(p.ColorArgb),InkPen);
  }
 }
 void DrawCoverage(DrawingContext dc,Row row,double w)
 {
  var y=row.Top+7;var hh=row.Height-14;dc.DrawRectangle(Gap,null,new Rect(HeaderWidth,y,Math.Max(0,w-HeaderWidth),hh));
  foreach(var b in bands)
  {
   if(b.Kind==PovKind.None)continue;var x0=X(b.StartMs);var x1=X(b.EndMs);if(x1<HeaderWidth||x0>w)continue;var l=Math.Max(HeaderWidth-2,x0);var r=Math.Min(w+2,x1);var rect=new Rect(l,y,Math.Max(1.5,r-l),hh);
   var weapon=b.Kind==PovKind.CameraAndWeapon;dc.DrawRoundedRectangle(weapon?Segment:Hatch,weapon?SegmentPen:HatchPen,rect,2,2);
   var t=T(weapon?"POV + weapon":"POV camera only",10.5,weapon?Text:B(0xFFB8B8B8));var tx=Math.Max(x0,HeaderWidth)+6;
   if(tx+t.Width+6<Math.Min(x1,w)){if(!weapon)dc.DrawRoundedRectangle(HatchLabelBack,null,new Rect(tx-3,y+2,t.Width+6,hh-4),2,2);Mid(dc,t,tx,y+hh/2);}
  }
 }
 void DrawKeys(DrawingContext dc,Row row,double w)
 {
  var y=row.Top;
  if(editable is { } range){dc.DrawRectangle(Dim,null,new Rect(HeaderWidth,y,Math.Max(0,w-HeaderWidth),row.Height));var ex0=X(range.Start);var ex1=X(range.End);dc.DrawRectangle(B(0xFF1C1C1C),null,new Rect(ex0,y,Math.Max(0,ex1-ex0),row.Height));}
  if(keys.Count>1){var k0=X(keys[0].TimeMs);var k1=X(keys[^1].TimeMs);dc.DrawRectangle(Range,null,new Rect(k0,y+9,Math.Max(0,k1-k0),row.Height-18));}
  for(var i=0;i<keys.Count;i++)
  {
   var x=X(keys[i].TimeMs);if(x<HeaderWidth-8||x>w+8)continue;var ghost=gesture==Gesture.DragKey&&keys[i].Id==gestureKey;if(ghost)dc.PushOpacity(.35);
   Diamond(dc,x,y+row.Height/2,6,i==selected?KeySelected:keys[i].Cut?CutFill:KeyFill,i==selected?SelectedPen:KeyPen);if(ghost)dc.Pop();
  }
 }
 // ---- overlay: playhead, key-drag ghost, hover card
 void RenderOverlay()
 {
  using var dc=overlay.RenderOpen();var w=ActualWidth;var h=ActualHeight;if(w<=HeaderWidth||h<=0||ViewEnd<=ViewStart)return;
  dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,0,w-HeaderWidth,h)));
  var gk=gesture==Gesture.DragKey?GestureKey():-1;
  if(gk>=0&&Rows().FirstOrDefault(r=>r.Kind==Lane.Keys) is {Height:>0} kr)
  {
   var gx=X(dragMs);dc.DrawLine(GhostPen,new Point(gx,RulerHeight),new Point(gx,h));Diamond(dc,gx,kr.Top+kr.Height/2,6.5,KeyFill,SelectedPen);
   var d=dragMs-keys[gk].TimeMs;var t=T($"Key {gk+1}  {TimelineInk.Sec(dragMs)}  ({(d>=0?"+":"−")}{(Math.Abs(d)/1000d).ToString("0.000",TimelineInk.Inv)})",10.5,KeyFill,true);
   var bx=Math.Clamp(gx-t.Width/2-6,HeaderWidth+2,Math.Max(HeaderWidth+2,w-t.Width-14));dc.DrawRoundedRectangle(Card,P(KeyFill,1),new Rect(bx,3,t.Width+12,RulerHeight-6),3,3);dc.DrawText(t,new Point(bx+6,3+(RulerHeight-6-t.Height)/2));
  }
  var px=X(playhead);if(px>=HeaderWidth-7&&px<=w+7)
  {
   dc.DrawLine(PlayheadPen,new Point(px,RulerHeight-2),new Point(px,h));dc.DrawGeometry(PlayheadFill,null,TimelineInk.Poly(new(px-6,3),new(px+6,3),new(px+6,14),new(px,RulerHeight-2),new(px-6,14)));
  }
  dc.Pop();
  if(hover is { } card)DrawCard(dc,card,w,h);
 }
 // hints and recorded-vs-inferred notes are drawn dimmer than the facts
 static bool Aside(string line)=>line.StartsWith("Click ",StringComparison.Ordinal)||line.StartsWith("Drag ",StringComparison.Ordinal)||line.StartsWith("Double-click ",StringComparison.Ordinal)||line.Contains("inferred",StringComparison.Ordinal)||line.Contains("codename",StringComparison.Ordinal)||line.Contains("not decoded",StringComparison.Ordinal)||line.Contains("assumed",StringComparison.Ordinal);
 // both POV kinds use the same camera: recorded root position + recorded view yaw/pitch, raised by a constant eye offset (MatchData.PovCamera)
 const string PovBasis="Camera from recorded position + view angles (eye height assumed)";
 void DrawCard(DrawingContext dc,HoverCard card,double w,double h)
 {
  var lines=card.Lines.Select((l,i)=>T(l,i==0?11.5:10.5,i==0?Text:Aside(l)?Label:B(0xFFA8A8A8),i==0)).ToArray();var cw=lines.Max(t=>t.Width)+18;var ch=lines.Sum(t=>t.Height)+10;
  var x=card.At.X+14;if(x+cw>w-2)x=card.At.X-14-cw;x=Math.Max(2,x);var y=card.At.Y-ch-10;if(y<2)y=Math.Min(h-ch-2,card.At.Y+20);y=Math.Max(2,y);
  dc.DrawRoundedRectangle(Card,CardPen,new Rect(x,y,cw,ch),4,4);var ty=y+5;foreach(var t in lines){dc.DrawText(t,new Point(x+9,ty));ty+=t.Height;}
 }
 // ---- hit testing
 int KeyAt(Point p){if(RowAt(p.Y) is not {Kind:Lane.Keys})return -1;var best=-1;var bd=7.0;for(var i=0;i<keys.Count;i++){var d=Math.Abs(X(keys[i].TimeMs)-p.X);if(d<=bd){bd=d;best=i;}}return best;}
 List<TimelineMarker> MarkersNear(Point p,double radius=6)
 {
  if(p.X<HeaderWidth||RowAt(p.Y) is not { } row)return [];
  IEnumerable<TimelineMarker> pool=row.Kind switch{Lane.Kills=>kills.Select(k=>k.Marker),Lane.Rounds=>spikes,
   Lane.Player=>kills.Where(k=>k.Killer==row.Player||k.Victim==row.Player).Select(k=>k.Marker).Concat(spikes.Where(m=>m.Player==row.Player)).Concat(ultimates.Where(m=>m.Player==row.Player)),_=>[]};
  return [..pool.Select(m=>(m,d:Math.Abs(X(m.TimeMs)-p.X))).Where(c=>c.d<=radius).OrderBy(c=>c.d).ThenBy(c=>c.m.TimeMs).Select(c=>c.m)];
 }
 (int Killer,int Victim) Pair(TimelineMarker m)=>m.Kind==MatchEventKind.Death?(m.OtherPlayer,m.Player):(m.Player,m.OtherPlayer);
 string Head(TimelineMarker m)=>m.Kind switch
 {
  MatchEventKind.Kill or MatchEventKind.Death=>$"{PlayerName(Pair(m).Killer)}  ›  {PlayerName(Pair(m).Victim)}",
  MatchEventKind.SpikePlant=>m.Player>=0?$"Spike planted · {PlayerName(m.Player)}":"Spike planted",MatchEventKind.SpikeDefuse=>m.Player>=0?$"Spike defused · {PlayerName(m.Player)}":"Spike defused",
  MatchEventKind.Ultimate=>$"Ultimate · {PlayerName(m.Player)}",_=>m.Kind.ToString()
 };
 string When(long ms)=>$"{TimelineInk.Clock(ms)}  ·  {TimelineInk.Sec(ms)}{RoundSuffix(ms)}";
 IEnumerable<TimelinePlayer> Involved(TimelineMarker m)=>new[]{m.Player,m.OtherPlayer}.Where(i=>i>=0&&i<players.Count).Distinct().Select(i=>players[i]);
 string Detail(TimelineMarker m)=>TimelineInk.SplitFlag(m.Label).Text;
 // one recorded-vs-inferred line for the players a card names (plus the marker label's own "[agent names inferred]" flag)
 string Basis(IEnumerable<TimelineMarker> ms){var list=ms.ToList();return TimelineInk.Basis(list.SelectMany(Involved).Distinct(),list.Any(m=>TimelineInk.SplitFlag(m.Label).Inferred))??"";}
 string[]? Describe(Point p)
 {
  if(p.X<0||p.Y<0||p.X>ActualWidth||p.Y>ActualHeight)return null;
  if(p.Y<RulerHeight)return p.X<HeaderWidth?null:[When(Clamp(Ms(p.X)))];
  if(RowAt(p.Y) is not { } row)return null;
  if(p.X<HeaderWidth)return row.Kind switch
  {
   Lane.Rounds=>["Rounds",$"{rounds.Count} rounds from recorded game-phase changes (phase meanings inferred)","Amber: spike planted · green: defused"],
   Lane.Kills=>players.Count>0?["Kills","▲ kill · ✕ death of the selected player; colour = killer's team",..(TimelineInk.Basis(players) is { } basis?new[]{basis+" (hover a player row for details)","Person names are not decoded"}:[]),playersExpanded?"Click to hide the player rows":"Click to show one row per player"]:["Kills"],
   Lane.Player=>[players[row.Player].Label,$"{players[row.Player].Kills} kills · {players[row.Player].Deaths} deaths (whole match)",TimelineInk.AgentNote(players[row.Player]),TimelineInk.TeamNote(players[row.Player]),"Person names are not decoded","Click to select this player"],
   Lane.Coverage=>[coverageLabel??"","Solid: POV + weapon (first-person weapon rebuilt)","Hatched: POV camera only (weapon not rebuilt)","Empty: no POV (dead / between rounds)",PovBasis],
   Lane.Keys=>[$"{cameraLabel} · {keys.Count} keys","Drag a key to retime it · right-click a key for options"],
   _=>null
  };
  switch(row.Kind)
  {
   case Lane.Keys:{var i=KeyAt(p);if(i<0)return null;var k=keys[i];return [$"Key {i+1} · {TimelineInk.Sec(k.TimeMs)}",$"FOV {k.Fov.ToString("0.#",TimelineInk.Inv)}°{(k.Cut?" · hard cut (older take)":"")}","Drag to retime · right-click for options"];}
   case Lane.Kills or Lane.Rounds or Lane.Player:
   {
    var near=MarkersNear(p);
    if(near.Count==1){var m=near[0];return [..new[]{Head(m),Detail(m),When(m.TimeMs),Basis(near),"Click to jump here"}.Where(s=>s.Length>0)];}
    if(near.Count>1)return [..new[]{$"{near.Count} events here · zoom in to separate"}.Concat(near.Take(5).Select(m=>$"{TimelineInk.Clock(m.TimeMs)}  {Head(m)}{(Detail(m).Length>0?" ("+Detail(m)+")":"")}")).Concat(near.Count>5?[$"+{near.Count-5} more"]:[]).Append(Basis(near)).Where(s=>s.Length>0)];
    var ms=Ms(p.X);
    if(row.Kind==Lane.Rounds&&rounds.FirstOrDefault(r=>r.StartMs<=ms&&ms<=r.EndMs) is { } round)return [$"Round {round.Number}",$"{TimelineInk.Clock(round.StartMs)} – {TimelineInk.Clock(round.EndMs)}  ({TimelineInk.Clock(round.EndMs-round.StartMs,false)})","Double-click to fit this round"];
    if(row.Kind==Lane.Player){var a=players[row.Player].Alive.FirstOrDefault(a=>a.Start<=ms&&ms<=a.End);if(a.End>a.Start)return [..new[]{players[row.Player].Label,$"Alive {TimelineInk.Clock(a.Start)} – {TimelineInk.Clock(a.End)}",TimelineInk.Basis([players[row.Player]])??""}.Where(s=>s.Length>0)];}
    return null;
   }
   case Lane.Coverage:
   {
    var ms=Ms(p.X);var b=bands.FirstOrDefault(b=>b.Kind!=PovKind.None&&b.StartMs<=ms&&ms<=b.EndMs);var span=b is null?"":$"{TimelineInk.Sec(b.StartMs)} – {TimelineInk.Sec(b.EndMs)}  ({((b.EndMs-b.StartMs)/1000d).ToString("0.0",TimelineInk.Inv)} s)";
    return b?.Kind switch{PovKind.CameraAndWeapon=>["POV + weapon",span,"First-person weapon rebuilt (validated span)",PovBasis],PovKind.CameraOnly=>["POV camera only",span,"Weapon not rebuilt",PovBasis],_=>["No POV here","Dead, between rounds or no recorded movement"]};
   }
  }
  return null;
 }
 // ---- input: left = scrub / click / drag key, right = pan / key menu, wheel = zoom, middle = untouched (AddKey belongs to the window)
 // a key gesture remembers the pressed key's Id (gestureKey); gestureIndex is only a cache of where that key is in the list
 const double ClickSlop=3;Gesture gesture;int gestureIndex=-1;string? gestureKey;TimelineMarker? gestureMarker;Point downAt;double panView0,panView1;bool panMoved;long dragMs;HoverCard? hover;
 Point Pos(MouseEventArgs e)=>PointerForChecks?.Invoke()??e.GetPosition(this);
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){if(LeftDown(Pos(e),e.ClickCount))e.Handled=true;}
 bool LeftDown(Point p,int clicks)
 {
  if(gesture!=Gesture.None)return true;hover=null;
  if(p.X<HeaderWidth)
  {
   // header clicks act on the first click only, so a double-click toggles / selects once
   if(RowAt(p.Y) is { } row){if(row.Kind==Lane.Kills&&players.Count>0){if(clicks<2)PlayersExpanded=!PlayersExpanded;return true;}if(row.Kind==Lane.Player){if(clicks<2){SelectedPlayer=row.Player;PlayerSelected?.Invoke(row.Player);}return true;}}
   RenderOverlay();return false;
  }
  if(clicks==2){FitAt(p);return true;}
  downAt=p;var key=KeyAt(p);
  if(key>=0){gesture=Gesture.PendingKey;gestureIndex=key;gestureKey=keys[key].Id;dragMs=keys[key].TimeMs;}
  else if(MarkersNear(p) is {Count:>0} near){gesture=Gesture.PendingMarker;gestureMarker=near[0];}
  else{gesture=Gesture.Scrub;Scrub?.Invoke(Clamp(Ms(p.X)));}
  CaptureMouse();RenderOverlay();return true;
 }
 long DragTime(double x){var ms=Clamp(Ms(x));var px=X(playhead);if(Math.Abs(x-px)<=5&&(PointerForChecks is not null||!Keyboard.IsKeyDown(Key.LeftAlt))&&playhead>=Min&&playhead<=Max)ms=playhead;return ms;}
 protected override void OnMouseMove(MouseEventArgs e)
 {
  var p=Pos(e);
  if(gesture!=Gesture.None&&PointerForChecks is null&&(gesture==Gesture.Pan?e.RightButton:e.LeftButton)!=MouseButtonState.Pressed){EndGesture();}
  switch(gesture)
  {
   // a key or marker press moved up to ClickSlop (3 px) is still a click
   case Gesture.PendingKey when Math.Abs(p.X-downAt.X)>ClickSlop:gesture=Gesture.DragKey;dragMs=DragTime(p.X);Cursor=Cursors.SizeWE;InvalidateVisual();break;
   case Gesture.DragKey:dragMs=DragTime(p.X);RenderOverlay();break;
   case Gesture.PendingMarker when Math.Abs(p.X-downAt.X)>ClickSlop:gesture=Gesture.Scrub;gestureMarker=null;Scrub?.Invoke(Clamp(Ms(p.X)));break;
   case Gesture.Scrub:Scrub?.Invoke(Clamp(Ms(p.X)));break;
   case Gesture.Pan:
   {
    var dx=p.X-downAt.X;if(Math.Abs(dx)>ClickSlop)panMoved=true;var d=dx/Width2*(panView1-panView0);var a=panView0-d;var b=panView1-d;if(a<Min){b+=Min-a;a=Min;}if(b>Max){a-=b-Max;b=Max;}
    ViewStart=Math.Max(Min,a);ViewEnd=Math.Min(Max,b);InvalidateVisual();break;
   }
   case Gesture.None:
   {
    var lines=Describe(p);hover=lines is null?null:new(p,lines);RenderOverlay();
    var row=RowAt(p.Y);Cursor=p.X<HeaderWidth?(row is {Kind:Lane.Player}||row is {Kind:Lane.Kills}&&players.Count>0?Cursors.Hand:Cursors.Arrow):p.Y<RulerHeight?Cursors.IBeam:KeyAt(p)>=0||MarkersNear(p).Count>0?Cursors.Hand:Cursors.IBeam;break;
   }
  }
 }
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(LeftUp(Pos(e)))e.Handled=true;}
 bool LeftUp(Point p)
 {
  var g=gesture;if(g is Gesture.None or Gesture.Pan)return false;if(g==Gesture.DragKey)dragMs=DragTime(p.X);
  var index=GestureKey();var marker=gestureMarker;var ms=dragMs;EndGesture();
  if(g==Gesture.PendingKey&&index>=0)KeyClicked?.Invoke(index);
  else if(g==Gesture.DragKey&&index>=0&&ms!=keys[index].TimeMs)KeyMoved?.Invoke(index,ms);
  else if(g==Gesture.PendingMarker&&marker is not null)MarkerClicked?.Invoke(marker);
  return true;
 }
 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
 {
  var p=Pos(e);if(p.X<HeaderWidth||gesture!=Gesture.None)return;
  hover=null;gesture=Gesture.Pan;downAt=p;panView0=ViewStart;panView1=ViewEnd;panMoved=false;gestureIndex=KeyAt(p);gestureKey=gestureIndex>=0?keys[gestureIndex].Id:null;Cursor=Cursors.ScrollWE;CaptureMouse();RenderOverlay();e.Handled=true;
 }
 protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
 {
  if(gesture!=Gesture.Pan)return;var key=GestureKey();var moved=panMoved;EndGesture();if(!moved&&key>=0)KeyContext?.Invoke(key);e.Handled=true;
 }
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(gesture!=Gesture.None&&PointerForChecks is null)EndGesture();}
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(gesture==Gesture.None&&hover is not null){hover=null;RenderOverlay();}}
 void EndGesture(){var redraw=gesture==Gesture.DragKey;gesture=Gesture.None;gestureMarker=null;gestureIndex=-1;gestureKey=null;Cursor=Cursors.Arrow;if(IsMouseCaptured)ReleaseMouseCapture();if(redraw)InvalidateVisual();RenderOverlay();}
 protected override void OnMouseWheel(MouseWheelEventArgs e){Zoom(Pos(e),e.Delta);e.Handled=true;}
 void Zoom(Point p,int delta)
 {
  if(delta==0||ViewEnd<=ViewStart||Max-Min<=100)return;var px=X(playhead);var at=Math.Abs(p.X-px)<=8&&playhead>=ViewStart&&playhead<=ViewEnd?playhead:Math.Clamp(Ms(Math.Max(HeaderWidth,p.X)),ViewStart,ViewEnd);
  var span=Math.Clamp((ViewEnd-ViewStart)*Math.Pow(1.25,-delta/120d),100,Max-Min);
  var a=at-(at-ViewStart)/(ViewEnd-ViewStart)*span;var b=a+span;if(a<Min){b+=Min-a;a=Min;}if(b>Max){a-=b-Max;b=Max;}ViewStart=Math.Max(Min,a);ViewEnd=Math.Min(Max,b);
  if(hover is not null){var lines=Describe(p);hover=lines is null?null:new(p,lines);}InvalidateVisual();
 }
 // double-click: keys row -> the keys; a round (any row) -> that round; a POV band -> that band; again on a fitted target -> whole range
 void FitAt(Point p)
 {
  var row=RowAt(p.Y);var ms=Ms(p.X);(double A,double B) target=(Min,Max);
  if(row is {Kind:Lane.Keys}&&keys.Count>0)target=keys.Count>1?(keys[0].TimeMs,keys[^1].TimeMs):(keys[0].TimeMs-2000,keys[0].TimeMs+2000);
  else if(row is {Kind:Lane.Coverage}&&bands.FirstOrDefault(b=>b.Kind!=PovKind.None&&b.StartMs<=ms&&ms<=b.EndMs) is { } band)target=(band.StartMs,band.EndMs);
  else if(rounds.FirstOrDefault(r=>r.StartMs<=ms&&ms<=r.EndMs) is { } round)target=(round.StartMs,round.EndMs);
  var v=FitView(target.A,target.B);if(Math.Abs(v.Start-ViewStart)<1&&Math.Abs(v.End-ViewEnd)<1)v=FitView(Min,Max);(ViewStart,ViewEnd)=v;hover=null;InvalidateVisual();
 }
}
