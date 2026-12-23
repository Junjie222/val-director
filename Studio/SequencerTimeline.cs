using System.Globalization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ValorantMvm;

// Timeline data fed by the app (from MatchData). Player/OtherPlayer are indexes into the TimelinePlayer list (-1 = none/world).
// Kill: Player = killer, OtherPlayer = victim. Death: Player = victim, OtherPlayer = killer (a Death that repeats a Kill is drawn once).
// Label is the detail line shown on hover (e.g. "Sheriff · headshot"); the "Reyna › Jett" text is built from the player labels.
// ColorArgb is drawn as the team colour. IsRecording (optional) puts a POV badge on the recording player. AgentInferred / TeamInferred
// (optional, default inferred) say whether the label's agent and team are recorded; Codename is the recorded agent codename. A player whose
// label is the bare codename (no display name known) is CodenameOnly. Labels that carry TimelineInk.InferredFlag keep it as a flag.
sealed record TimelineRound(int Number,long StartMs,long EndMs)
{public uint WinnerArgb {get;init;} public string Score {get;init;}="";public IReadOnlyList<string> Facts {get;init;}=[];}
sealed record TimelinePlayer(string Label,uint ColorArgb,char Team,int Kills,int Deaths,IReadOnlyList<(long Start,long End)> Alive,bool IsRecording=false,bool AgentInferred=true,bool TeamInferred=true,string Codename="")
{public bool IsSceneActor {get;init;} public string TeamName {get;init;}="";public bool CodenameOnly=>!AgentInferred&&Codename.Length>0&&TimelineInk.Agent(Label)==Codename;}
sealed record TimelineMarker(long TimeMs,int Player,int OtherPlayer,MatchEventKind Kind,string Label);
sealed record TimelineBand(long StartMs,long EndMs,PovKind Kind);
// A highlight label for the Moments lane (MatchMoments via TimelineFeed.Moments). Id is the caller's moment id; Priority decides which label
// stays when labels collide at overview scale (the others become dots that still hover and click).
sealed record TimelineMoment(int Id,long StartMs,long EndMs,int Player,string Badge,string Title,string Detail,string Basis,uint Argb,int Priority);
// Scene keys for the timeline: one lane per animated property (Id is the SceneKeyCatalog id). Value is the display text; Gated = the
// property's switch is off, so its keys have no effect (drawn dim).
sealed record SceneLaneKey(long TimeMs,string Ease,string Value);
sealed record SceneLane(string Id,string Label,IReadOnlyList<SceneLaneKey> Keys,bool Gated);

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
 // Team A first, then team B, then players without a known team; stable inside a team.
 public static int[] TeamOrder(IReadOnlyList<TimelinePlayer> players)=>[..Enumerable.Range(0,players.Count).OrderBy(i=>players[i].Team switch{'A'=>0,'B'=>1,_=>2})];
 // recorded vs inferred, for hover text: agent display names come from codename knowledge, teams are not recorded, names never decoded
 public const string InferredFlag="[agent names inferred]";
 public static (string Text,bool Inferred) SplitFlag(string label){var i=label.IndexOf(InferredFlag,StringComparison.Ordinal);return i<0?(label,false):((label[..i]+label[(i+InferredFlag.Length)..]).Trim(),true);}
 public static string AgentNote(TimelinePlayer p){var a=Agent(p.Label);return p.CodenameOnly?$"{a}: recorded agent codename; display name unknown offline":p.AgentInferred?(p.Codename.Length>0&&p.Codename!=a?$"{a}: display name inferred from agent codename {p.Codename}":$"{a}: agent name inferred"):$"{a}: agent name recorded";}
 public static string TeamNote(TimelinePlayer p)=>!MatchTeams.Known(p.Team)?"Team unknown":$"Team {(p.TeamName.Length>0?p.TeamName:p.Team)}: {(p.TeamInferred?"inferred, not recorded":"recorded")}";
 public static string? Basis(IEnumerable<TimelinePlayer> who,bool labelInferred=false)
 {
  var list=who.ToList();var agent=labelInferred||list.Any(p=>p.AgentInferred);var team=list.Any(p=>p.TeamInferred);var parts=new List<string>();
  if(agent||team)parts.Add(agent&&team?"Agent names and teams inferred":agent?"Agent names inferred":"Teams inferred");if(list.Any(p=>!MatchTeams.Known(p.Team)))parts.Add("Teams unknown");
  parts.AddRange(list.Where(p=>p.CodenameOnly).Select(p=>$"{Agent(p.Label)} = codename, display name unknown").Distinct());return parts.Count==0?null:string.Join(" · ",parts);
 }
 public static StreamGeometry Poly(params Point[] points){var g=new StreamGeometry();using(var ctx=g.Open()){ctx.BeginFigure(points[0],true,true);for(var i=1;i<points.Length;i++)ctx.LineTo(points[i],true,false);}g.Freeze();return g;}
}

// Timeline over the whole match. The ruler carries two bars: the playback loop (green, upper) and the render work area (blue, lower).
// Keyframe lanes come right under Rounds (campath keys, Scene keys and their property lanes) so a short panel shows them without scrolling;
// the match lanes follow. An optional Moments lane labels highlights (multi-kills, clutches, ...). The selected-player lane is always scoped to that player; optional global kills have a separate,
// explicitly named Match events lane. Kill/death ink has the same meaning on either team. One row per player appears only when
// PlayersExpanded (team bar, agent, K/D; alive bars and markers), Player-camera coverage (POV + weapon solid, camera only hatched, none
// empty) and shot-camera keys. Left-drag on empty track scrubs; drag a key to retime it; right-drag pans (middle stays free for AddKey);
// right-click a key for its menu; wheel zooms around the cursor; double-click fits. The playhead, key-drag ghost and hover card are on an
// overlay visual, so moving the playhead during playback does not redraw the tracks.
sealed partial class SequencerTimeline : FrameworkElement
{
 public const double HeaderWidth=168,RulerHeight=44,LoopBarTop=19,LoopBarHeight=7,WorkBarTop=31,WorkBarHeight=10,RowHeight=24,RoundsHeight=24,MomentsHeight=22,KillsHeight=30,MatchEventsHeight=24,PlayerHeight=20,SceneLaneHeight=18,CoverageHeight=32,BottomPad=2;
 enum Lane{Rounds,Moments,Kills,MatchEvents,Player,Coverage,Keys,Speed,Scene,SceneProperty}
 readonly record struct Row(Lane Kind,double Top,double Height,int Player);
 readonly record struct KillMark(TimelineMarker Marker,int Killer,int Victim);
 enum Gesture{None,Scrub,PendingKey,DragKey,PendingMarker,Pan,WorkStart,WorkEnd,WorkMove,LoopStart,LoopEnd,LoopMove,PendingMoment,PendingScene,DragScene,Marquee,PendingSpeed,DragSpeed}
 sealed record HoverCard(Point At,string[] Lines);
 public long Min {get;private set;}public long Max {get;private set;}=1;
 public double ViewStart {get;private set;}public double ViewEnd {get;private set;}=1;
 double verticalViewOffset;
 // The physical ScrollViewer reports its content offset so the ruler can stay at the viewport top.
 public double VerticalViewOffset{get=>verticalViewOffset;set{var next=double.IsFinite(value)?Math.Max(0,value):0;if(next==verticalViewOffset)return;verticalViewOffset=next;hover=null;InvalidateVisual();RenderOverlay();}}
 ReplayWorkArea? workArea;
 public ReplayWorkArea WorkArea=>workArea??ReplayWorkArea.Full(Min,Max);
 public event Action<ReplayWorkArea>? WorkAreaChanged;
 public void SetWorkArea(ReplayWorkArea? area,bool notify=false)
 {
  var next=area?.ClampTo(Min,Max);if(workArea==next)return;workArea=next;hover=null;InvalidateVisual();if(notify)WorkAreaChanged?.Invoke(WorkArea);
 }
 public void SetWorkAreaStart(long ms)=>SetWorkArea(WorkArea.WithStart(ms,Min,Max),true);
 public void SetWorkAreaEnd(long ms)=>SetWorkArea(WorkArea.WithEnd(ms,Min,Max),true);
 public void ResetWorkArea()=>SetWorkArea(null,true);
 // Playback loop: In / Out marks plus on / off, owned here like the work area. A mark may exist on its own (the
 // loop is "incomplete" and cannot run); Loop is the usable range only. LoopChanged reports every edit made through the timeline or these
 // commands (SetLoopState with notify=false restores a saved state silently). LoopArmed asks the window to bring the playhead to In when it
 // is outside, after the loop is switched on or its whole range is set while on; single In / Out marks
 // never move the playhead. Off keeps the marks (drawn hollow).
 long? loopIn,loopOut;bool loopEnabled;
 public ReplayWorkArea? Loop=>PlaybackLoop.Usable(loopIn,loopOut)?new(loopIn!.Value,loopOut!.Value):null;
 public long? LoopIn=>loopIn;public long? LoopOut=>loopOut;public bool LoopEnabled=>loopEnabled;
 public ReplayWorkArea? ActiveLoop=>loopEnabled?Loop:null;
 public CineLoop? LoopState=>loopIn is null&&loopOut is null?null:new(){StartMs=loopIn,EndMs=loopOut,Enabled=loopEnabled};
 public event Action<CineLoop?>? LoopChanged;public event Action? LoopArmed;
 public void SetLoopState(CineLoop? state,bool notify=false)=>SetMarks(Mark(state?.StartMs),Mark(state?.EndMs),state?.Enabled==true,notify);
 long? Mark(long? ms)=>ms is { } t?Math.Clamp(t,Min,Max):null;
 void SetMarks(long? start,long? end,bool enabled,bool notify)
 {
  if(start is { } s&&end is { } e&&e<=s)end=null;var on=enabled&&(start is not null||end is not null);
  if(loopIn==start&&loopOut==end&&loopEnabled==on)return;loopIn=start;loopOut=end;loopEnabled=on;hover=null;InvalidateVisual();if(notify)LoopChanged?.Invoke(LoopState);
 }
 // The whole range at once (drags, moments, menus): crossing swaps, at least PlaybackLoop.MinMs; enabled = null keeps on / off.
 public void SetLoopRange(ReplayWorkArea range,bool? enabled=null,bool arm=true)
 {
  var r=PlaybackLoop.Range(range.StartMs,range.EndMs,Min,Max);SetMarks(r.StartMs,r.EndMs,enabled??loopEnabled,true);if(arm&&loopEnabled)LoopArmed?.Invoke();
 }
 public void SetLoopIn(long ms){var (s,e)=PlaybackLoop.WithIn(loopIn,loopOut,ms,Min,Max);SetMarks(s,e,loopEnabled,true);}
 public void SetLoopOut(long ms){var (s,e)=PlaybackLoop.WithOut(loopIn,loopOut,ms,Min,Max);SetMarks(s,e,loopEnabled,true);}
 // On with no usable range seeds one (PlaybackLoop.Seed: a lone mark + 6 s, the active campath's keys, or the playhead + 6 s).
 public void ToggleLoop()
 {
  if(loopEnabled){SetMarks(loopIn,loopOut,false,true);return;}
  if(Loop is { } usable)SetLoopRange(usable,true);else SetLoopRange(PlaybackLoop.Seed(loopIn,loopOut,[..keys.Select(k=>k.TimeMs).Order()],playhead,Min,Max),true);
 }
 public void ClearLoop()=>SetMarks(null,null,false,true);
 // Blender-style "A to B" (A moves to B): Loop to work area: the loop takes the work area's range (on / off kept); Work area to loop: the work area takes the loop's range.
 public void LoopToWorkArea()=>SetLoopRange(WorkArea,null,false);
 public bool WorkAreaToLoop(){if(Loop is not { } l)return false;SetWorkArea(l,true);return true;}
 // A scrub drag is in progress (the loop never wraps under it).
 public bool IsScrubbing=>gesture==Gesture.Scrub;
 // Moments lane (shown when moments are set and MomentsVisible). MomentClicked: a left click on a label; MomentContext: right click.
 TimelineMoment[] moments=[];bool momentsVisible;int selectedMoment=-1;readonly List<(Rect Bounds,TimelineMoment Moment)> momentHits=[];
 public bool MomentsVisible{get=>momentsVisible;set{if(momentsVisible==value)return;momentsVisible=value;hover=null;InvalidateMeasure();InvalidateVisual();}}
 public int SelectedMoment{get=>selectedMoment;set{if(selectedMoment==value)return;selectedMoment=value;InvalidateVisual();}}
 public event Action<TimelineMoment>? MomentClicked,MomentContext;
 public void SetMoments(IReadOnlyList<TimelineMoment> list){moments=[..list.OrderBy(m=>m.StartMs).ThenByDescending(m=>m.Priority)];momentHits.Clear();hover=null;InvalidateMeasure();InvalidateVisual();}
 internal IReadOnlyList<TimelineMoment> MomentsForChecks=>moments;internal List<string> MomentLabelsDrawn {get;}=[];internal int MomentDotsDrawn {get;private set;}
 internal Rect? MomentBoundsForChecks(int id){foreach(var h in momentHits)if(h.Moment.Id==id)return h.Bounds;return null;}
 long playhead;public long Playhead{get=>playhead;set{if(playhead==value)return;playhead=value;RenderOverlay();}}
 IReadOnlyList<TimelineRound> rounds=[];IReadOnlyList<TimelinePlayer> players=[];KillMark[] kills=[];TimelineMarker[] spikes=[],ultimates=[];int selectedPlayer=-1;
 IReadOnlyList<TimelineBand> bands=[];string? coverageLabel;IReadOnlyList<CameraKey> keys=[];int selected=-1;string? cameraLabel;(long Start,long End)? editable;
 bool playersExpanded,coverageVisible,allKillsVisible;
 public bool CoverageVisible{get=>coverageVisible;set{if(coverageVisible==value)return;coverageVisible=value;hover=null;InvalidateMeasure();InvalidateVisual();}}
 public bool AllKillsVisible{get=>allKillsVisible;set{if(allKillsVisible==value)return;allKillsVisible=value;hover=null;InvalidateMeasure();InvalidateVisual();}}
 public bool PlayersExpanded{get=>playersExpanded;set{if(playersExpanded==value)return;playersExpanded=value;hover=null;InvalidateMeasure();InvalidateVisual();PlayersExpandedChanged?.Invoke(value);}}
 public int SelectedPlayer{get=>selectedPlayer;set{if(selectedPlayer==value)return;selectedPlayer=value;hover=null;selectedLabelHits.Clear();InvalidateVisual();}}
 public event Action? ViewChanged;public event Action<long>? Scrub;public event Action<int>? KeyClicked,KeyDoubleClicked,KeyContext,PlayerSelected;public event Action<int,long>? KeyMoved;public event Action<IReadOnlyCollection<string>,long>? KeysMoved;
 public event Action<TimelineMarker>? MarkerClicked;public event Action<bool>? PlayersExpandedChanged;
 // Camera selection uses IDs, so edits and retiming cannot redirect a batch delete to a different key.
 readonly HashSet<string> keySelection=[];string? keySelectionScope;
 public IReadOnlyCollection<string> KeySelection=>keySelection;
 public string? PrimarySelectedKeyId=>selected>=0&&selected<keys.Count&&keySelection.Contains(keys[selected].Id)?keys[selected].Id:keys.FirstOrDefault(k=>keySelection.Contains(k.Id))?.Id;
 public event Action? KeySelectionChanged;
 internal ModifierKeys? ModifiersForChecks;ModifierKeys SelectionModifiers=>ModifiersForChecks??Keyboard.Modifiers;
 public void ClearKeySelection(){if(keySelection.Count==0&&selected<0)return;keySelection.Clear();selected=-1;InvalidateVisual();KeySelectionChanged?.Invoke();}
 public void SelectCameraKey(int index,bool additive=false)
 {
  if(index<0||index>=keys.Count)return;ClearSceneSelection();var id=keys[index].Id;
  if(additive&&!keySelection.Add(id))keySelection.Remove(id);else if(!additive){keySelection.Clear();keySelection.Add(id);}
  selected=keySelection.Contains(id)?index:keys.ToList().FindIndex(k=>keySelection.Contains(k.Id));InvalidateVisual();KeySelectionChanged?.Invoke();
 }
 internal void SelectCameraKeys(IEnumerable<string> ids)
 {
  ClearSceneSelection();keySelection.Clear();foreach(var id in ids)if(keys.Any(k=>k.Id==id))keySelection.Add(id);selected=keys.ToList().FindIndex(k=>keySelection.Contains(k.Id));InvalidateVisual();KeySelectionChanged?.Invoke();
 }
 // Dragging one key of a selection drags them all.
 bool DraggingSelection=>gesture==Gesture.DragKey&&keySelection.Count>1&&gestureKey is not null&&keySelection.Contains(gestureKey);
 // Scene keys: a summary lane (every key time) that expands into one lane per animated property. Property null = every key at that time.
 // Selected scene keys, as (property, time). Press selects, Shift or Ctrl adds, dragging an empty lane draws a selection box.
 readonly HashSet<(string Id,long Time)> sceneSelection=[];Point marqueeTo;bool marqueeMoved,marqueeCamera,marqueeAdding;ModifierKeys keyDownModifiers;
 public IReadOnlyCollection<(string Id,long Time)> SceneSelection=>sceneSelection;public event Action<IReadOnlyCollection<(string Id,long Time)>,long>? SceneKeysMoved;
 IEnumerable<(string Id,long Time)> SceneItems(string? id,long time)=>sceneLanes.Where(l=>(id is null||l.Id==id)&&l.Keys.Any(k=>k.TimeMs==time)).Select(l=>(l.Id,time));
 public void ClearSceneSelection(){if(sceneSelection.Count==0)return;sceneSelection.Clear();InvalidateVisual();}
 void SelectMarquee()
 {
  double x0=Math.Min(downAt.X,marqueeTo.X),x1=Math.Max(downAt.X,marqueeTo.X),y0=Math.Min(downAt.Y,marqueeTo.Y),y1=Math.Max(downAt.Y,marqueeTo.Y);
  if(marqueeCamera)
  {
   if(!marqueeAdding)keySelection.Clear();var row=Rows().FirstOrDefault(r=>r.Kind==Lane.Keys);
   if(row.Height>0&&row.Top<=y1&&row.Top+row.Height>=y0)foreach(var k in keys)if(X(k.TimeMs)>=x0&&X(k.TimeMs)<=x1)keySelection.Add(k.Id);
   ClearSceneSelection();selected=keys.ToList().FindIndex(k=>keySelection.Contains(k.Id));InvalidateVisual();return;
  }
  foreach(var row in Rows()){if(row.Top>y1||row.Top+row.Height<y0)continue;if(row.Kind==Lane.Scene){foreach(var l in sceneLanes)foreach(var k in l.Keys)if(X(k.TimeMs)>=x0&&X(k.TimeMs)<=x1)sceneSelection.Add((l.Id,k.TimeMs));}else if(row.Kind==Lane.SceneProperty){var l=sceneLanes[row.Player];foreach(var k in l.Keys)if(X(k.TimeMs)>=x0&&X(k.TimeMs)<=x1)sceneSelection.Add((l.Id,k.TimeMs));}}
  InvalidateVisual();
 }
 public event Action<long>? SceneKeyClicked;public event Action<string?,long,long>? SceneKeyMoved;public event Action<string?,long>? SceneKeyContext;public event Action<string>? ScenePropertyClicked;
 IReadOnlyList<SceneLane> sceneLanes=[];long[] sceneTimes=[];string sceneSig="";bool? sceneChoice;double visibleHeight;
 // Property lanes open by themselves while they all fit in VisibleHeight (the panel's viewport; 0 = unknown, open) and fold into the
 // summary lane when they would not. A header click is the user's choice and holds for the rest of the session.
 public bool SceneExpanded{get=>sceneChoice??(visibleHeight<=0||SceneLanesBottom<=visibleHeight+.5);set{if(sceneChoice==value)return;var was=SceneExpanded;sceneChoice=value;if(was==value)return;hover=null;InvalidateMeasure();InvalidateVisual();}}
 public bool SceneExpandedByUser=>sceneChoice is not null;
 double SceneLanesBottom=>RulerHeight+(rounds.Count>0||spikes.Length>0?RoundsHeight:0)+(cameraLabel is not null?RowHeight:0)+RowHeight+sceneLanes.Count*SceneLaneHeight;
 public double VisibleHeight{get=>visibleHeight;set{var next=double.IsFinite(value)?Math.Max(0,value):0;if(next==visibleHeight)return;var was=SceneExpanded;visibleHeight=next;if(was!=SceneExpanded){hover=null;InvalidateMeasure();InvalidateVisual();}}}
 public void SetSceneKeys(IReadOnlyList<SceneLane> lanes)
 {
  var sig=string.Join("|",lanes.Select(l=>l.Id+":"+l.Gated+":"+string.Join(",",l.Keys.Select(k=>k.TimeMs+"/"+k.Ease+"/"+k.Value))));if(sig==sceneSig)return;sceneSig=sig;sceneLanes=lanes;
  sceneSelection.RemoveWhere(k=>!lanes.Any(l=>l.Id==k.Id&&l.Keys.Any(x=>x.TimeMs==k.Time)));sceneTimes=[..lanes.SelectMany(l=>l.Keys.Select(k=>k.TimeMs)).Distinct().Order()];if(gesture is Gesture.PendingScene or Gesture.DragScene)EndGesture();hover=null;InvalidateMeasure();InvalidateVisual();
 }
 internal int SceneLaneCountForChecks=>sceneLanes.Count;internal bool SceneLaneGatedForChecks(string id)=>sceneLanes.Any(l=>l.Id==id&&l.Gated);internal long[] SceneTimesForChecks=>sceneTimes;
 internal void ClickSceneHeaderForChecks()=>SceneExpanded=!SceneExpanded;
 static Brush B(uint argb)=>TimelineInk.B(argb);
 static Pen P(Brush brush,double thickness,DashStyle? dash=null){var p=new Pen(brush,thickness);if(dash is not null)p.DashStyle=dash;p.Freeze();return p;}
 static readonly Brush Back=B(0xFF161616),HeaderBack=B(0xFF1E1E1E),RulerBack=B(0xFF232323),RowAlt=B(0xFF1A1A1A),Tick=B(0xFF3A3A3A),Label=B(0xFF8C8C8C),Text=B(0xFFD4D4D4),
  Segment=B(0xFF24507E),SegmentEdge=B(0xFF3A78B8),KeyFill=B(0xFFF0A330),KeySelected=B(0xFFFFFFFF),CutFill=B(0xFFE05A4A),PlayheadFill=B(0xFFE8622C),Range=B(0x40F0A330),Gap=B(0xFF101010),Dim=B(0x66000000),
  LoopOn=B(0xFF6DD47A),RoundOdd=B(0xFF2B2B2B),RoundEven=B(0xFF242424),Plant=B(0xFFE8B84A),Defused=B(0xFF4CC38A),Card=B(0xF41F1F1F),SelectedRow=B(0xFF1C2734),Keycap=B(0xFFA2ADB4),KeycapInk=B(0xFF12161A),HatchLabelBack=B(0xD8121A24),Hatch=MakeHatch();
 internal const uint KillArgb=0xFF61C5B5,DeathArgb=0xFFEA7B83;
 static readonly Pen TickPen=P(Tick,1),PlayheadPen=P(PlayheadFill,1.5),KeyPen=P(B(0xFF101010),1),SelectedPen=P(B(0xFFFFFFFF),1.5),RowLine=P(B(0xFF101010),1),GridPen=P(B(0x18FFFFFF),1),
  SegmentPen=P(SegmentEdge,1),HatchPen=P(B(0xFF2D5A8A),1),RoundPen=P(B(0xFF383838),1),InkPen=P(B(0xFF0C0C0C),1.2),CardPen=P(B(0xFF3E3E3E),1),GhostPen=P(KeyFill,1,DashStyles.Dash),LegendPen=P(B(0xFF4A4A4A),1),TeamSplit=P(B(0xFF3A3A3A),1),LoopGuidePen=P(B(0x704CC25A),1),LoopDashPen=P(B(0xA04CC25A),1,DashStyles.Dash),LoopHandlePen=P(B(0xFF0F2A14),1);
 static Brush MakeHatch()
 {
  var d=new DrawingGroup();d.Children.Add(new GeometryDrawing(B(0xFF15212E),null,new RectangleGeometry(new Rect(0,0,6,6))));var pen=P(B(0xFF2F5C8C),1.6);
  d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(-1,7),new Point(7,-1))));d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(-1,1),new Point(1,-1))));d.Children.Add(new GeometryDrawing(null,pen,new LineGeometry(new Point(5,7),new Point(7,5))));
  var b=new DrawingBrush(d){TileMode=TileMode.Tile,Viewport=new Rect(0,0,6,6),ViewportUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,6,6),ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill};b.Freeze();return b;
 }
 readonly DrawingVisual overlay=new();readonly Dictionary<(string,double,Brush,bool,double,double),FormattedText> texts=[];
 readonly List<(Rect Bounds,List<TimelineMarker> Markers)> selectedLabelHits=[];
 internal void ScrubForChecks(long ms)=>Scrub?.Invoke(ms);
 internal Func<Point>? PointerForChecks;internal int RenderCount {get;private set;}internal List<string> LabelsDrawn {get;}=[];internal string? HoverText=>hover is null?null:string.Join("\n",hover.Lines);internal string? KillsCaptionForChecks {get;private set;}
 internal double XForChecks(double ms)=>X(ms);internal double MsForChecks(double x)=>Ms(x);internal double TrackWidthForChecks=>Width2;internal int KillMarksForChecks=>kills.Length;internal int VisibleKillMarksForChecks=>kills.Count(k=>Emphasis(k)!=0);internal int MatchEventMarksForChecks=>allKillsVisible?kills.Length:0;
 internal string SelectedHeaderForChecks=>selectedPlayer>=0&&selectedPlayer<players.Count?$"{Short(selectedPlayer)} · {kills.Count(k=>k.Killer==selectedPlayer)} kills · {kills.Count(k=>k.Victim==selectedPlayer)} deaths":"Select a player";
 internal IReadOnlyList<(long TimeMs,int Killer,int Victim,string Kind,string Label,uint Color)> SelectedEventsForChecks=>[..kills.Where(k=>Emphasis(k)!=0).Select(k=>(k.Marker.TimeMs,k.Killer,k.Victim,Emphasis(k)==1?"Kill":"Death",SelectedLabel(k),Emphasis(k)==1?KillArgb:DeathArgb))];
 internal (double Top,double Height)? LaneForChecks(string lane,int player=-1){if(lane=="WorkArea")return(WorkBarTop,WorkBarHeight);if(lane=="Loop")return(LoopBarTop,LoopBarHeight);var kind=Enum.Parse<Lane>(lane);foreach(var r in Rows())if(r.Kind==kind&&(kind!=Lane.Player||r.Player==player))return(r.Top,r.Height);return null;}
 internal (double Start,double End) FitViewForChecks(double start,double end)=>FitView(start,end);internal long[] KeyTimesForChecks=>[..keys.Select(k=>k.TimeMs)];
 internal IReadOnlyList<(string Lane,double Top,double Height,int Index)> RowsForChecks=>[..Rows().Select(r=>(r.Kind.ToString(),r.Top,r.Height,r.Player))];
 public SequencerTimeline(){ClipToBounds=true;Focusable=false;Cursor=Cursors.Arrow;ForceCursor=true;VerticalAlignment=VerticalAlignment.Top;AddVisualChild(overlay);scrubPanTimer=new DispatcherTimer(DispatcherPriority.Input,Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};scrubPanTimer.Tick+=ScrubPanTick;Unloaded+=(_,_)=>EndGesture();}
 protected override int VisualChildrenCount=>1;
 protected override Visual GetVisualChild(int index)=>index==0?overlay:throw new ArgumentOutOfRangeException(nameof(index));
 public void SetRange(long min,long max,bool fit){var same=Min==min&&Max==Math.Max(min+1,max);Min=min;Max=Math.Max(min+1,max);if(workArea is not null)workArea=workArea.ClampTo(Min,Max);loopIn=Mark(loopIn);loopOut=Mark(loopOut);if(loopIn is { } li&&loopOut is { } lo&&lo<=li)loopOut=null;if(fit||ViewStart<Min||ViewEnd>Max||ViewEnd<=ViewStart)Fit(Min,Max);else if(!same)InvalidateVisual();}
 public void SetMatch(IReadOnlyList<TimelineRound> matchRounds,IReadOnlyList<TimelinePlayer> matchPlayers,IReadOnlyList<TimelineMarker> markers,int selectedPlayer)
 {
  rounds=[..matchRounds.OrderBy(r=>r.StartMs)];players=matchPlayers;this.selectedPlayer=selectedPlayer;selectedLabelHits.Clear();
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
 public void SetScopedKeys(IReadOnlyList<CameraKey> cameraKeys,string? label,int selectedKey,string selectionScope)=>ApplyKeys(cameraKeys,label,selectedKey,null,selectionScope);
 (string Id,long TimeMs,bool Cut,double Fov)[] keySig=[];
 void ApplyKeys(IReadOnlyList<CameraKey> cameraKeys,string? label,int selectedKey,(long Start,long End)? range,string? selectionScope=null)
 {
  var sig=cameraKeys.Select(k=>(k.Id,k.TimeMs,k.Cut,k.Fov)).ToArray();keys=cameraKeys;
  var scope=selectionScope??label;var scopeChanged=scope!=keySelectionScope;
  if(scopeChanged){if(gesture==Gesture.Marquee)EndGesture();keySelection.Clear();keySelectionScope=scope;}
  keySelection.RemoveWhere(id=>!cameraKeys.Any(k=>k.Id==id));
  if(selectedKey>=0&&selectedKey<cameraKeys.Count&&(scopeChanged||selectedKey!=selected)&&!keySelection.Contains(cameraKeys[selectedKey].Id)){keySelection.Clear();keySelection.Add(cameraKeys[selectedKey].Id);}
  if(!scopeChanged&&sig.SequenceEqual(keySig)&&label==cameraLabel&&selectedKey==selected&&range==editable)return;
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
  CoverageVisible=true;TimelineBand[] next=[..windows.Select(w=>new TimelineBand(w.StartMs,w.EndMs,PovKind.CameraAndWeapon))];var label=windows.Count>0?"Replay data":null;
  if(!next.SequenceEqual(bands)||label!=coverageLabel){bands=next;coverageLabel=label;InvalidateMeasure();InvalidateVisual();}ApplyKeys(cameraKeys,cameraTrack,selectedKey,editableRange);
 }
 // Slides the view without zooming; the timeline scrollbar drives this.
 public void ScrollViewTo(double start){var span=ViewEnd-ViewStart;if(span<=0)return;start=Math.Clamp(start,Min,Math.Max(Min,Max-span));if(start==ViewStart)return;ViewStart=start;ViewEnd=start+span;selectedLabelHits.Clear();ViewChanged?.Invoke();InvalidateVisual();}
 public void Fit(double start,double end){(ViewStart,ViewEnd)=FitView(start,end);selectedLabelHits.Clear();ViewChanged?.Invoke();InvalidateVisual();}
 // Brings [start, end] on screen by panning, never zooming, leaving RevealMargin of the view between it and the edge it was
 // past. Already on screen: no move. Wider than the view: its start is shown.
 const double RevealMargin=.03;
 public void Reveal(long start,long end)
 {
  var span=ViewEnd-ViewStart;if(span<=0)return;var margin=span*RevealMargin;double t0;
  if(start<ViewStart||end>ViewEnd&&end-start>span-2*margin)t0=start-margin;   // off the left edge, or too wide to fit: show its start
  else if(end>ViewEnd)t0=end+margin-span;                                     // off the right edge: bring its end in
  else return;
  t0=Math.Clamp(t0,Min,Math.Max(Min,Max-span));ViewStart=t0;ViewEnd=t0+span;selectedLabelHits.Clear();ViewChanged?.Invoke();InvalidateVisual();
 }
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
  if(cameraLabel is not null)Add(Lane.Keys,RowHeight);if(SpeedLaneShown)Add(Lane.Speed,SpeedHeight);
  if(sceneLanes.Count>0){Add(Lane.Scene,RowHeight);if(SceneExpanded)for(var i=0;i<sceneLanes.Count;i++)Add(Lane.SceneProperty,SceneLaneHeight,i);}
  if(players.Count>0||kills.Length>0){Add(Lane.Kills,KillsHeight);if(playersExpanded)foreach(var i in TimelineInk.TeamOrder(players))Add(Lane.Player,PlayerHeight,i);}
  if(momentsVisible&&moments.Length>0)Add(Lane.Moments,MomentsHeight);
  if(allKillsVisible&&kills.Length>0)Add(Lane.MatchEvents,MatchEventsHeight);
  if(coverageVisible&&!string.IsNullOrEmpty(coverageLabel))Add(Lane.Coverage,CoverageHeight);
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
  RenderCount++;var w=ActualWidth;var h=ActualHeight;var rows=Rows();LabelsDrawn.Clear();selectedLabelHits.Clear();
  dc.DrawRectangle(Back,null,new Rect(0,0,w,h));dc.DrawRectangle(RulerBack,null,new Rect(0,0,w,RulerHeight));dc.DrawRectangle(HeaderBack,null,new Rect(0,0,HeaderWidth,h));
  for(var r=0;r<rows.Count;r++)
  {
   var row=rows[r];if(row.Kind==Lane.Player&&row.Player==selectedPlayer)dc.DrawRectangle(SelectedRow,null,new Rect(0,row.Top,w,row.Height));else if(r%2==1)dc.DrawRectangle(RowAlt,null,new Rect(HeaderWidth,row.Top,Math.Max(0,w-HeaderWidth),row.Height));
   dc.DrawLine(RowLine,new(0,row.Top+row.Height),new(w,row.Top+row.Height));
   if(row.Kind==Lane.Player&&r>0&&rows[r-1].Kind==Lane.Player&&players[rows[r-1].Player].Team!=players[row.Player].Team)dc.DrawLine(TeamSplit,new(0,row.Top+.5),new(w,row.Top+.5));
   DrawHeader(dc,row);
  }
  dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,0,Math.Max(0,w-HeaderWidth),h)));
  foreach(var row in rows)switch(row.Kind){case Lane.Rounds:DrawRounds(dc,row,w);break;case Lane.Moments:DrawMoments(dc,row,w);break;case Lane.Kills:DrawKills(dc,row,w);break;case Lane.MatchEvents:DrawMatchEvents(dc,row,w);break;case Lane.Player:DrawPlayer(dc,row,w);break;case Lane.Coverage:DrawCoverage(dc,row,w);break;case Lane.Keys:DrawKeys(dc,row,w);break;case Lane.Speed:DrawSpeed(dc,row,w);break;case Lane.Scene:DrawSceneSummary(dc,row,w);break;case Lane.SceneProperty:DrawSceneProperty(dc,row,w);break;}
  var area=WorkArea;var rightEdge=Math.Max(HeaderWidth,w);var ax0=Math.Clamp(X(area.StartMs),HeaderWidth,rightEdge);var ax1=Math.Clamp(X(area.EndMs),HeaderWidth,rightEdge);
  if(ax0>HeaderWidth)dc.DrawRectangle(B(0x42000000),null,new Rect(HeaderWidth,RulerHeight,ax0-HeaderWidth,Math.Max(0,h-RulerHeight)));
  if(ax1<w)dc.DrawRectangle(B(0x42000000),null,new Rect(ax1,RulerHeight,w-ax1,Math.Max(0,h-RulerHeight)));
  if(ActiveLoop is { } guides)foreach(var lx in new[]{X(guides.StartMs),X(guides.EndMs)})if(lx>=HeaderWidth&&lx<=w)dc.DrawLine(LoopGuidePen,new Point(lx,RulerHeight),new Point(lx,h));
  DrawRuler(dc,w,h,true);
  dc.Pop();
  // The coloured bars and handles identify these ranges; keep the ruler free of repeated labels.
  RenderOverlay();
 }
 void DrawRuler(DrawingContext dc,double w,double h,bool grid)
 {
  // seconds when zoomed in, m:ss across the match
  var span=ViewEnd-ViewStart;double[] steps=[10,20,50,100,200,500,1000,2000,5000,10000,15000,30000,60000,120000,300000,600000];var step=steps.FirstOrDefault(s=>s/span*Width2>=80,600000);
  for(var t=Math.Ceiling(ViewStart/step)*step;t<=ViewEnd;t+=step)
  {
   var x=X(t);dc.DrawLine(TickPen,new Point(x,RulerHeight-9),new Point(x,RulerHeight));if(grid)dc.DrawLine(GridPen,new Point(x,RulerHeight),new Point(x,h));
   var label=step>=10000?TimelineInk.Clock((long)t,false):step>=1000?(t/1000).ToString("0.#",TimelineInk.Inv)+" s":(t/1000).ToString(step>=100?"0.0":"0.00",TimelineInk.Inv);dc.DrawText(T(label,10.5,Label),new Point(x+3,3));
   for(var m=1;m<5;m++){var xm=X(t+step*m/5);if(xm<w)dc.DrawLine(TickPen,new Point(xm,RulerHeight-4),new Point(xm,RulerHeight));}
  }
  DrawLoop(dc,w);DrawWorkArea(dc,w);
 }
 void DrawHeader(DrawingContext dc,Row row)
 {
  var mid=row.Top+row.Height/2;
  switch(row.Kind)
  {
   case Lane.Moments:{Mid(dc,Icon("",11,Label),10,mid);Mid(dc,T("Moments",12,Text),30,mid);var n=T(moments.Length.ToString(TimelineInk.Inv),10.5,Label);Mid(dc,n,HeaderWidth-8-n.Width,mid);break;}
   case Lane.Rounds:Mid(dc,Icon("",11,Label),10,mid);Mid(dc,T("Rounds",12,Text),30,mid);if(rounds.Count>0)Mid(dc,T($"R1–R{rounds[^1].Number}",10.5,Label),HeaderWidth-8-T($"R1–R{rounds[^1].Number}",10.5,Label).Width,mid);break;
   case Lane.Kills:
   {
    var caption=selectedPlayer<0?"Select a player":$"{kills.Count(k=>k.Killer==selectedPlayer)} kills · {kills.Count(k=>k.Victim==selectedPlayer)} deaths";KillsCaptionForChecks=caption;
    Mid(dc,T(selectedPlayer<0?"Player events":Short(selectedPlayer),12,Text,true,HeaderWidth-20),10,row.Top+9);
    Mid(dc,T(caption,10.5,Label,false,HeaderWidth-20),10,row.Top+22);
    break;
   }
   case Lane.Speed:DrawSpeedHeader(dc,row);break;
   case Lane.MatchEvents:Mid(dc,T("Match events",11.5,Text,false,HeaderWidth-45),10,mid);var total=T(kills.Length.ToString(TimelineInk.Inv),10,Label);Mid(dc,total,HeaderWidth-10-total.Width,mid);break;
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
    Mid(dc,Icon("",11,Label),10,mid);var n=T(keySelection.Count>1?$"{keySelection.Count} selected":keys.Count==1?"1 key":$"{keys.Count} keys",10.5,keySelection.Count>1?KeySelected:Label);Mid(dc,n,HeaderWidth-8-n.Width,mid);Mid(dc,T(cameraLabel??"",12,Text,false,HeaderWidth-44-n.Width),30,mid);
    break;
   }
   case Lane.Scene:
   {
    Mid(dc,Icon(SceneExpanded?"\uE70D":"\uE76C",9,Label),10,mid);Mid(dc,Icon("\uE706",11,SceneInk),24,mid);var n=T(sceneLanes.Count==1?"1 property":$"{sceneLanes.Count} properties",10.5,Label);Mid(dc,n,HeaderWidth-8-n.Width,mid);Mid(dc,T("Scene keys",12,Text,false,HeaderWidth-52-n.Width),42,mid);
    break;
   }
   case Lane.SceneProperty:
   {
    var lane=sceneLanes[row.Player];dc.DrawRectangle(SceneInk,null,new Rect(0,row.Top+3,2,row.Height-6));var n=T(lane.Keys.Count.ToString(TimelineInk.Inv),10,Label);Mid(dc,n,HeaderWidth-8-n.Width,mid);Mid(dc,T(lane.Label,11,lane.Gated?Label:Text,false,HeaderWidth-48-n.Width),24,mid);
    break;
   }
  }
 }
 // Work area: a bar along the bottom of the ruler. Drag a handle to trim, drag the bar to slide both ends.
 // Speed ramps for rendered output (TimeCurve.cs), drawn inside the work-area bar: amber where slower than 1x, teal where faster.
 TimeCurvePoint[]? timeCurve;
 internal TimeCurvePoint[]? TimeCurve{get=>timeCurve;set{if(ReferenceEquals(timeCurve,value))return;timeCurve=value;DropSpeed();InvalidateMeasure();InvalidateVisual();}}
 internal event Action<long,int>? SpeedRampRequested;internal event Action? TimeCurveCleared;
 // Frozen moments (FrozenMoment.cs): a white tick on the work-area bar at each held replay time.
 FreezePoint[]? freezes;
 internal FreezePoint[]? Freezes{get=>freezes;set{if(ReferenceEquals(freezes,value))return;freezes=value;DropSpeed();InvalidateMeasure();InvalidateVisual();}}
 internal event Action<long,int>? FreezeRequested;internal event Action? FreezesCleared;
 void DrawWorkArea(DrawingContext dc,double w)
 {
  var area=WorkArea;var a=X(area.StartMs);var b=X(area.EndMs);var y=WorkBarTop;var hh=WorkBarHeight;var left=Math.Max(HeaderWidth,a);var right=Math.Min(w,b);
  if(right>left){dc.DrawRoundedRectangle(B(gesture==Gesture.WorkMove?0xC06FA6DAu:0x995B91C8u),null,new Rect(left,y,right-left,hh),2,2);dc.DrawLine(P(B(0x6091BCE2),1),new Point(left,y+.5),new Point(right,y+.5));}
  if(ValorantMvm.TimeCurve.Active(timeCurve))
   for(var x=Math.Max(HeaderWidth,0d);x<w;x+=2)
   {
    var s=ValorantMvm.TimeCurve.SpeedAt(timeCurve!,Ms(x));if(Math.Abs(s-1)<.01)continue;var depth=Math.Clamp(Math.Abs(Math.Log(s))/Math.Log(12),.15,1);
    dc.DrawRectangle(B(((uint)(80+175*depth)<<24)|(s<1?0x00F0A330u:0x0045C8B8u)),null,new Rect(x,y+hh*(1-depth),2,hh*depth));
   }
  if(freezes is not null)foreach(var f in freezes){var fx=X(f.TimeMs);if(fx<HeaderWidth||fx>w)continue;dc.DrawRectangle(B(0xFFF4F7FA),P(B(0xFF15283B),1),new Rect(fx-2,y-4,4,hh+8));}
  foreach(var x in new[]{a,b}){if(x<HeaderWidth-7||x>w+7)continue;dc.DrawRoundedRectangle(B(0xFFB7D7F3),P(B(0xFF15283B),1),new Rect(x-3.5,y-3,7,hh+5),1.5,1.5);}
 }
 // "on · 5 s", "off · 5 s", "set out" (a lone In: incomplete), "set in", "too short" or "none".
 string LoopHeaderState=>Loop is { } l?(loopEnabled?"on · ":"off · ")+(l.DurationMs/1000d).ToString("0.###",TimelineInk.Inv)+" s":loopIn is not null&&loopOut is not null?"too short":loopIn is not null?(loopEnabled?"on · set out":"set out"):loopOut is not null?(loopEnabled?"on · set in":"set in"):"none";
 internal string LoopHeaderForChecks=>LoopHeaderState;
 // Playback loop (upper ruler bar, green): solid while on, hollow dashed while off; same handles and slide as the work area. A lone mark
 // (incomplete loop) is its handle plus a short dashed stub on the side still open.
 void DrawLoop(DrawingContext dc,double w)
 {
  var y=LoopBarTop;var hh=LoopBarHeight;var on=loopEnabled;var handle=B(on?0xFFA8E6AFu:0xFF71917Au);
  void Handle(double x){if(x>=HeaderWidth-7&&x<=w+7)dc.DrawRoundedRectangle(handle,LoopHandlePen,new Rect(x-3,y-2,6,hh+3),1.5,1.5);}
  if(Loop is { } l)
  {
   var a=X(l.StartMs);var b=X(l.EndMs);var left=Math.Max(HeaderWidth,a);var right=Math.Min(w,b);
   if(right>left){var r=new Rect(left,y,right-left,hh);if(on)dc.DrawRoundedRectangle(B(gesture==Gesture.LoopMove?0xE06CD47Au:0xB04CC25Au),null,r,2,2);else dc.DrawRoundedRectangle(B(0x284CC25A),LoopDashPen,r,2,2);}
   Handle(a);Handle(b);return;
  }
  foreach(var (mark,side) in new[]{(loopIn,1),(loopOut,-1)})
  {
   if(mark is not { } m)continue;var x=X(m);var stub=new Rect(side>0?x:x-34,y,34,hh);
   var fade=new LinearGradientBrush(Color.FromArgb(on?(byte)0xB0:(byte)0x70,0x4C,0xC2,0x5A),Color.FromArgb(0,0x4C,0xC2,0x5A),side>0?0:180);fade.Freeze();dc.DrawRoundedRectangle(fade,null,stub,2,2);Handle(x);
  }
 }
 bool Mine(TimelineMoment m)=>selectedPlayer<0||m.Player==selectedPlayer;
 // Labels are placed by (selected player's first, then priority); a label that would overlap one already placed becomes a dot.
 void DrawMoments(DrawingContext dc,Row row,double w)
 {
  momentHits.Clear();MomentLabelsDrawn.Clear();MomentDotsDrawn=0;var top=row.Top;var placed=new List<(double L,double R)>();var dots=new List<TimelineMoment>();
  foreach(var m in moments){var x0=X(m.StartMs);var x1=X(m.EndMs);if(x1<HeaderWidth-2||x0>w+2||x1-x0<3)continue;dc.DrawRoundedRectangle(B(TimelineInk.Alpha(m.Argb,Mine(m)?(byte)0x80:(byte)0x34)),null,new Rect(x0,top+row.Height-5,x1-x0,3),1.5,1.5);}
  foreach(var m in moments.OrderByDescending(Mine).ThenByDescending(m=>m.Priority).ThenBy(m=>m.StartMs))
  {
   var x=X(m.StartMs);if(x<HeaderWidth-80||x>w+2)continue;var mine=Mine(m);var t=T(m.Badge,9,B(0xFF0E1114),true);var r=new Rect(x,top+3,Math.Ceiling(t.Width+8),row.Height-9);
   if(placed.Any(q=>r.Left<q.R+3&&r.Right>q.L-3)){dots.Add(m);continue;}
   placed.Add((r.Left,r.Right));if(!mine)dc.PushOpacity(.55);dc.DrawRoundedRectangle(B(m.Argb),m.Id==selectedMoment?SelectedPen:null,r,3,3);dc.DrawText(t,new Point(r.Left+4,Math.Round(r.Top+(r.Height-t.Height)/2)));if(!mine)dc.Pop();
   momentHits.Add((r,m));MomentLabelsDrawn.Add(m.Badge);
  }
  foreach(var m in dots){var x=X(m.StartMs);var cy=top+row.Height-3.5;dc.DrawEllipse(B(TimelineInk.Alpha(m.Argb,Mine(m)?(byte)0xFF:(byte)0x90)),m.Id==selectedMoment?SelectedPen:InkPen,new Point(x,cy),2.6,2.6);momentHits.Add((new Rect(x-4,top+row.Height-9,8,9),m));MomentDotsDrawn++;}
 }
 void Badge(DrawingContext dc,double x,double mid){var t=T("POV",8.5,KeycapInk,true);var r=new Rect(x,Math.Round(mid-6),t.Width+8,12);dc.DrawRoundedRectangle(Keycap,null,r,3,3);dc.DrawText(t,new Point(x+4,Math.Round(mid-t.Height/2)));}
 void DrawRounds(DrawingContext dc,Row row,double w)
 {
  var y=row.Top+4;var hh=row.Height-8;
  foreach(var r in rounds)
  {
   var x0=X(r.StartMs);var x1=X(r.EndMs);if(x1<HeaderWidth||x0>w)continue;dc.DrawRoundedRectangle(r.Number%2==1?RoundOdd:RoundEven,RoundPen,new Rect(x0,y,Math.Max(1,x1-x0),hh),2,2);
   if(r.WinnerArgb!=0)dc.DrawRectangle(B(r.WinnerArgb),null,new Rect(x0+1,y+hh-3,Math.Max(1,x1-x0-2),2.5));
   var t=T($"R{r.Number}",10.5,Text,true);var lx=Math.Max(x0,HeaderWidth)+5;if(lx+t.Width+3<x1)Mid(dc,t,lx,y+hh/2);
   if(r.Score.Length>0){var s=T(r.Score,10,Label);lx+=t.Width+6;if(lx+s.Width+3<x1)Mid(dc,s,lx,y+hh/2);}
  }
  foreach(var m in spikes){var x=X(m.TimeMs);if(x<HeaderWidth-8||x>w+8)continue;if(m.Kind==MatchEventKind.SpikePlant)Spike(dc,x,row.Top+row.Height/2,1);else DefuseMark(dc,x,row.Top+row.Height/2,1);}
 }
 int Emphasis(in KillMark k)=>selectedPlayer<0?0:k.Killer==selectedPlayer?1:k.Victim==selectedPlayer?2:0;
 // A recorded death whose killer is not known (a fall, the spike, no matching hit).
 static bool Alone(TimelineMarker m)=>m.Kind==MatchEventKind.Death&&m.OtherPlayer<0;
 string SelectedLabel(in KillMark k)=>Emphasis(k)==1?$"Kill: {Short(k.Victim)}":Alone(k.Marker)?"Death: unknown":$"Death: {Short(k.Killer)}";
 void DrawKills(DrawingContext dc,Row row,double w)
 {
  var top=row.Top;var visible=kills.Where(k=>Emphasis(k)!=0&&X(k.Marker.TimeMs)>=HeaderWidth-4&&X(k.Marker.TimeMs)<=w+4).ToArray();
  foreach(var k in visible)
  {
   var x=X(k.Marker.TimeMs);dc.DrawLine(TimelineInk.P(Emphasis(k)==1?KillArgb:DeathArgb,2,true),new Point(x,top+17),new Point(x,top+27));
  }
  // At overview scale, name a cluster explicitly instead of silently dropping colliding event labels. Every tick keeps its exact time.
  var groups=new List<List<KillMark>>();foreach(var k in visible){if(groups.Count==0||X(k.Marker.TimeMs)-X(groups[^1][^1].Marker.TimeMs)>=105)groups.Add([]);groups[^1].Add(k);}
  foreach(var group in groups)
  {
   var nKill=group.Count(k=>Emphasis(k)==1);var nDeath=group.Count-nKill;
   var label=group.Count==1?SelectedLabel(group[0]):nDeath==0?$"Kill: {nKill}":nKill==0?$"Death: {nDeath}":$"Kill: {nKill} · Death: {nDeath}";
   var x=group.Average(k=>X(k.Marker.TimeMs));var ink=nDeath==0?B(KillArgb):nKill==0?B(DeathArgb):Text;var text=T(label,10.5,ink,false,102);var left=Math.Clamp(x-text.Width/2,HeaderWidth+2,Math.Max(HeaderWidth+2,w-12-text.Width));dc.DrawText(text,new Point(left,top+1));LabelsDrawn.Add(label);selectedLabelHits.Add((new Rect(left,top+1,text.Width,16),[..group.Select(k=>k.Marker)]));
  }
 }
 void DrawMatchEvents(DrawingContext dc,Row row,double w)
 {
  foreach(var k in kills){var x=X(k.Marker.TimeMs);if(x<HeaderWidth-2||x>w+2)continue;dc.DrawLine(TimelineInk.P(TimelineInk.Alpha(PlayerArgb(k.Killer),0xA0),1.4,true),new Point(x,row.Top+7),new Point(x,row.Top+row.Height-6));}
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
   if(k.Victim==i)Cross(dc,x,cy,3,DeathArgb,1.7);else Triangle(dc,x,cy,4,7,B(KillArgb),InkPen);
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
  bool Chosen(CameraKey key)
  {
   if(gesture!=Gesture.Marquee||!marqueeCamera||!marqueeMoved)return keySelection.Contains(key.Id);
   var x=X(key.TimeMs);return (marqueeAdding&&keySelection.Contains(key.Id))||(x>=Math.Min(downAt.X,marqueeTo.X)&&x<=Math.Max(downAt.X,marqueeTo.X));
  }
  for(var i=0;i<keys.Count;i++)
  {
   var x=X(keys[i].TimeMs);if(x<HeaderWidth-8||x>w+8)continue;var ghost=gesture==Gesture.DragKey&&(keys[i].Id==gestureKey||DraggingSelection&&keySelection.Contains(keys[i].Id));if(ghost)dc.PushOpacity(.35);
   var chosen=Chosen(keys[i]);Diamond(dc,x,y+row.Height/2,6,chosen?KeySelected:keys[i].Cut?CutFill:KeyFill,chosen?SelectedPen:KeyPen);if(ghost)dc.Pop();
  }
 }
 // ---- scene keys
 static readonly Brush SceneInk=B(0xFFE0B04A),SceneSpan=B(0x2EF0A330),SceneSpanGated=B(0x18A0A0A0);
 // After Effects key shapes: linear = diamond, ease = hourglass (half for ease in / out), smooth (auto Bezier) = circle, hold = square out.
 internal static void SceneKeyShape(DrawingContext dc,double x,double y,double r,string ease,Brush fill,Pen pen)
 {
  if(ease==SceneKeyEase.Smooth){dc.DrawEllipse(fill,pen,new Point(x,y),r*.82,r*.82);return;}
  var flatIn=ease is SceneKeyEase.Ease or SceneKeyEase.EaseIn;var flatOut=ease is SceneKeyEase.Ease or SceneKeyEase.EaseOut;var holdOut=ease==SceneKeyEase.Hold;
  var pts=new List<Point>{new(x,y-r)};
  if(holdOut){pts.Add(new(x+r*.8,y-r));pts.Add(new(x+r*.8,y+r));}else if(flatOut){pts.Add(new(x+r*.8,y-r));pts.Add(new(x+r*.2,y));pts.Add(new(x+r*.8,y+r));}else pts.Add(new(x+r,y));
  pts.Add(new(x,y+r));
  if(flatIn){pts.Add(new(x-r*.8,y+r));pts.Add(new(x-r*.2,y));pts.Add(new(x-r*.8,y-r));}else pts.Add(new(x-r,y));
  dc.DrawGeometry(fill,pen,TimelineInk.Poly([..pts]));
 }
 void DrawSceneSummary(DrawingContext dc,Row row,double w)
 {
  var cy=row.Top+row.Height/2;if(sceneTimes.Length>1){var a=X(sceneTimes[0]);var b=X(sceneTimes[^1]);dc.DrawRectangle(SceneSpan,null,new Rect(a,cy-4,Math.Max(0,b-a),8));}
  foreach(var t in sceneTimes){var x=X(t);if(x<HeaderWidth-8||x>w+8)continue;var ghost=gesture==Gesture.DragScene&&gestureScene is null&&t==sceneFrom;if(ghost)dc.PushOpacity(.35);var chosen=t==playhead||sceneSelection.Any(k=>k.Time==t);Diamond(dc,x,cy,6,chosen?KeySelected:SceneInk,chosen?SelectedPen:KeyPen);if(ghost)dc.Pop();}
 }
 void DrawSceneProperty(DrawingContext dc,Row row,double w)
 {
  var lane=sceneLanes[row.Player];var cy=row.Top+row.Height/2;var k=lane.Keys;
  if(k.Count>1){var a=X(k[0].TimeMs);var b=X(k[^1].TimeMs);dc.DrawRectangle(lane.Gated?SceneSpanGated:SceneSpan,null,new Rect(a,cy-3,Math.Max(0,b-a),6));}
  foreach(var key in k)
  {
   var x=X(key.TimeMs);if(x<HeaderWidth-8||x>w+8)continue;var ghost=gesture==Gesture.DragScene&&gestureScene==lane.Id&&key.TimeMs==sceneFrom;if(ghost)dc.PushOpacity(.35);
   var chosen=key.TimeMs==playhead||sceneSelection.Contains((lane.Id,key.TimeMs));SceneKeyShape(dc,x,cy,5,key.Ease,chosen?KeySelected:lane.Gated?B(0xFF8A7650):k.Count==1?CutFill:SceneInk,chosen?SelectedPen:KeyPen);if(ghost)dc.Pop();
  }
 }
 // (property id or null for the summary lane, key time) under the pointer
 (bool Hit,string? Id,long TimeMs) SceneKeyAt(Point p)
 {
  if(p.X<HeaderWidth||RowAt(p.Y) is not { } row)return(false,null,0);double best=7;(bool,string?,long) hit=(false,null,0);
  if(row.Kind==Lane.Scene){foreach(var t in sceneTimes){var d=Math.Abs(X(t)-p.X);if(d<=best){best=d;hit=(true,null,t);}}}
  else if(row.Kind==Lane.SceneProperty){var lane=sceneLanes[row.Player];foreach(var k in lane.Keys){var d=Math.Abs(X(k.TimeMs)-p.X);if(d<=best){best=d;hit=(true,lane.Id,k.TimeMs);}}}
  return hit;
 }
 string? gestureScene;long sceneFrom;bool sceneRightHit;string? sceneRightId;long sceneRightTime;
 internal void DragSceneKeyForChecks(string? id,long from,long to){SceneKeyMoved?.Invoke(id,from,to);}
 // ---- overlay: playhead, key-drag ghost, hover card
 void RenderOverlay()
 {
  using var dc=overlay.RenderOpen();var w=ActualWidth;var h=ActualHeight;if(w<=HeaderWidth||h<=0||ViewEnd<=ViewStart)return;
  var rulerTop=VerticalViewOffset;
  if(rulerTop>0)
  {
   dc.PushTransform(new TranslateTransform(0,rulerTop));dc.DrawRectangle(RulerBack,null,new Rect(0,0,w,RulerHeight));dc.DrawRectangle(HeaderBack,null,new Rect(0,0,HeaderWidth,RulerHeight));
   dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,0,w-HeaderWidth,RulerHeight)));DrawRuler(dc,w,RulerHeight,false);dc.Pop();dc.Pop();
  }
  void BodyClip()=>dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,rulerTop+RulerHeight,w-HeaderWidth,Math.Max(0,h-rulerTop-RulerHeight))));
  dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth,0,w-HeaderWidth,h)));
  var gk=gesture==Gesture.DragKey?GestureKey():-1;
  if(gk>=0&&Rows().FirstOrDefault(r=>r.Kind==Lane.Keys) is {Height:>0} kr)
  {
   var gx=X(dragMs);BodyClip();dc.DrawLine(GhostPen,new Point(gx,rulerTop+RulerHeight),new Point(gx,h));if(DraggingSelection)foreach(var k in keys)if(k.Id!=gestureKey&&keySelection.Contains(k.Id))Diamond(dc,X(k.TimeMs+dragMs-keys[gk].TimeMs),kr.Top+kr.Height/2,6.5,KeyFill,SelectedPen);Diamond(dc,gx,kr.Top+kr.Height/2,6.5,KeyFill,SelectedPen);dc.Pop();
   var d=dragMs-keys[gk].TimeMs;var t=T($"{(DraggingSelection?keySelection.Count+" keys":"Key "+(gk+1))}  {TimelineInk.Sec(dragMs)}  ({(d>=0?"+":"−")}{(Math.Abs(d)/1000d).ToString("0.000",TimelineInk.Inv)})",10.5,KeyFill,true);
   var bx=Math.Clamp(gx-t.Width/2-6,HeaderWidth+2,Math.Max(HeaderWidth+2,w-t.Width-14));dc.DrawRoundedRectangle(Card,P(KeyFill,1),new Rect(bx,rulerTop+3,t.Width+12,RulerHeight-6),3,3);dc.DrawText(t,new Point(bx+6,rulerTop+3+(RulerHeight-6-t.Height)/2));
  }
  if(gesture==Gesture.Marquee&&marqueeMoved){BodyClip();dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30,0xE0,0xB0,0x4A)),SelectedPen,new Rect(downAt,marqueeTo));dc.Pop();}
  if(gesture==Gesture.DragScene)
  {
   var row=Rows().FirstOrDefault(r=>gestureScene is null?r.Kind==Lane.Scene:r.Kind==Lane.SceneProperty&&sceneLanes[r.Player].Id==gestureScene);var gx=X(dragMs);BodyClip();dc.DrawLine(GhostPen,new Point(gx,rulerTop+RulerHeight),new Point(gx,h));
   if(row.Height>0){if(gestureScene is null)Diamond(dc,gx,row.Top+row.Height/2,6.5,SceneInk,SelectedPen);else SceneKeyShape(dc,gx,row.Top+row.Height/2,5.5,sceneLanes[row.Player].Keys.FirstOrDefault(k=>k.TimeMs==sceneFrom)?.Ease??SceneKeyEase.Linear,SceneInk,SelectedPen);}
   dc.Pop();
   var d=dragMs-sceneFrom;var t=T($"{(gestureScene is null?"Scene keys":sceneLanes.FirstOrDefault(l=>l.Id==gestureScene)?.Label??"Key")}  {TimelineInk.Sec(dragMs)}  ({(d>=0?"+":"−")}{(Math.Abs(d)/1000d).ToString("0.000",TimelineInk.Inv)})",10.5,SceneInk,true);
   var bx=Math.Clamp(gx-t.Width/2-6,HeaderWidth+2,Math.Max(HeaderWidth+2,w-t.Width-14));dc.DrawRoundedRectangle(Card,P(SceneInk,1),new Rect(bx,rulerTop+3,t.Width+12,RulerHeight-6),3,3);dc.DrawText(t,new Point(bx+6,rulerTop+3+(RulerHeight-6-t.Height)/2));
  }
  var px=X(playhead);if(px>=HeaderWidth-7&&px<=w+7)
  {
   dc.DrawLine(PlayheadPen,new Point(px,rulerTop+RulerHeight-2),new Point(px,h));dc.DrawGeometry(PlayheadFill,null,TimelineInk.Poly(new(px-6,rulerTop+3),new(px+6,rulerTop+3),new(px+6,rulerTop+14),new(px,rulerTop+RulerHeight-2),new(px-6,rulerTop+14)));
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
 int WorkHandleAt(Point p)
 {
  if(p.Y<WorkBarTop-5||p.Y>RulerHeight+1||p.X<HeaderWidth-8)return 0;var area=WorkArea;var a=Math.Abs(X(area.StartMs)-p.X);var b=Math.Abs(X(area.EndMs)-p.X);
  if(Math.Min(a,b)<=6)return a<=b?1:2;return p.X>X(area.StartMs)&&p.X<X(area.EndMs)&&p.Y>=WorkBarTop-2?3:0;
 }
 bool InLoopZone(Point p)=>p.Y>=LoopBarTop-4&&p.Y<WorkBarTop-5;
 // 1 = in handle, 2 = out handle, 3 = the bar (slide); 0 = none. A lone mark is only its handle.
 int LoopHandleAt(Point p)
 {
  if(!InLoopZone(p)||p.X<HeaderWidth-8)return 0;var a=loopIn is { } i?Math.Abs(X(i)-p.X):double.MaxValue;var b=loopOut is { } o?Math.Abs(X(o)-p.X):double.MaxValue;
  if(Math.Min(a,b)<=6)return a<=b?1:2;return Loop is { } l&&p.X>X(l.StartMs)&&p.X<X(l.EndMs)?3:0;
 }
 string Keys3=>$"{Keybinds.Describe(KeyAction.SetLoopIn)} / {Keybinds.Describe(KeyAction.SetLoopOut)} set in / out at the playhead · {Keybinds.Describe(KeyAction.ToggleLoop)} toggles · right-click for options";
 string[] LoopCard()=>Loop is { } l?[$"Playback loop · {(loopEnabled?"on":"off")}",$"{TimelineInk.Clock(l.StartMs)} – {TimelineInk.Clock(l.EndMs)}  ({(l.DurationMs/1000d).ToString("0.###",TimelineInk.Inv)} s) · playhead {PlaybackLoop.Where(playhead,l)}","Drag a handle to trim (crossing swaps in / out) · drag the bar to slide it · double-click to fit",Keys3,"Playback only: renders use the work area"]:
  loopIn is null&&loopOut is null?["Playback loop","No loop set",Keys3,$"On with no loop: the active campath's keys, else {PlaybackLoop.DefaultMs/1000} s from the playhead"]:
  [$"Playback loop · incomplete{(loopEnabled?" (on)":"")}",loopIn is { } i&&loopOut is { } o?$"In {TimelineInk.Clock(i)}, out {TimelineInk.Clock(o)}: under {PlaybackLoop.MinMs} ms apart":loopIn is { } i2?$"In {TimelineInk.Clock(i2)} · set an out point after it":$"Out {TimelineInk.Clock(loopOut!.Value)} · set an in point before it",
   $"It runs once both marks are at least {PlaybackLoop.MinMs} ms apart; {Keybinds.Describe(KeyAction.ToggleLoop)} closes a lone mark with {PlaybackLoop.DefaultMs/1000} s",Keys3];
 List<TimelineMoment> MomentsAt(Point p){if(p.X<HeaderWidth||RowAt(p.Y) is not {Kind:Lane.Moments})return [];return [..momentHits.Where(h=>h.Bounds.Contains(p)).Select(h=>h.Moment).Distinct()];}
 internal Cursor CursorAtForChecks(Point p)=>CursorAt(p);
 Cursor CursorAt(Point p)
 {
  var handle=WorkHandleAt(p);if(handle is 1 or 2)return Cursors.SizeWE;if(handle==3)return Cursors.SizeAll;var lh=LoopHandleAt(p);if(lh is 1 or 2)return Cursors.SizeWE;if(lh==3)return Cursors.SizeAll;var row=RowAt(p.Y);
  if(p.X<HeaderWidth)return row is {Kind:Lane.Player or Lane.Scene or Lane.SceneProperty}||InLoopZone(p)?Cursors.Hand:Cursors.Arrow;
  return KeyAt(p)>=0||SpeedAt(p).Kind!=0||SceneKeyAt(p).Hit||MarkersNear(p).Count>0||MomentsAt(p).Count>0?Cursors.Hand:Cursors.Arrow;
 }
 int KeyAt(Point p){if(RowAt(p.Y) is not {Kind:Lane.Keys})return -1;var best=-1;var bd=7.0;for(var i=0;i<keys.Count;i++){var d=Math.Abs(X(keys[i].TimeMs)-p.X);if(d<=bd){bd=d;best=i;}}return best;}
 List<TimelineMarker> MarkersNear(Point p,double radius=6)
 {
  if(p.X<HeaderWidth||RowAt(p.Y) is not { } row)return [];
  if(row.Kind==Lane.Kills)foreach(var label in selectedLabelHits)if(label.Bounds.Contains(p))return [..label.Markers.OrderBy(m=>Math.Abs(X(m.TimeMs)-p.X)).ThenBy(m=>m.TimeMs)];
  IEnumerable<TimelineMarker> pool=row.Kind switch{Lane.Kills=>kills.Where(k=>Emphasis(k)!=0).Select(k=>k.Marker),Lane.MatchEvents=>kills.Select(k=>k.Marker),Lane.Rounds=>spikes,
   Lane.Player=>kills.Where(k=>k.Killer==row.Player||k.Victim==row.Player).Select(k=>k.Marker).Concat(spikes.Where(m=>m.Player==row.Player)).Concat(ultimates.Where(m=>m.Player==row.Player)),_=>[]};
  return [..pool.Select(m=>(m,d:Math.Abs(X(m.TimeMs)-p.X))).Where(c=>c.d<=radius).OrderBy(c=>c.d).ThenBy(c=>c.m.TimeMs).Select(c=>c.m)];
 }
 (int Killer,int Victim) Pair(TimelineMarker m)=>m.Kind==MatchEventKind.Death?(m.OtherPlayer,m.Player):(m.Player,m.OtherPlayer);
 string Head(TimelineMarker m)=>m.Kind switch
 {
  MatchEventKind.Death when Alone(m)=>$"{PlayerName(m.Player)} died · killer unknown",
  MatchEventKind.Kill or MatchEventKind.Death=>$"{PlayerName(Pair(m).Killer)}  ›  {PlayerName(Pair(m).Victim)}",
  MatchEventKind.SpikePlant=>m.Player>=0?$"Spike planted · {PlayerName(m.Player)}":"Spike planted",MatchEventKind.SpikeDefuse=>m.Player>=0?$"Spike defused · {PlayerName(m.Player)}":"Spike defused",
  MatchEventKind.Ultimate=>$"Ultimate · {PlayerName(m.Player)}",_=>m.Kind.ToString()
 };
 string SelectedHead(TimelineMarker m){var (killer,victim)=Pair(m);return killer==selectedPlayer?$"{Short(selectedPlayer)} killed {PlayerName(victim)}":Alone(m)?$"{Short(selectedPlayer)} died · killer unknown":$"{Short(selectedPlayer)} died to {PlayerName(killer)}";}
 string When(long ms)=>$"{TimelineInk.Clock(ms)}  ·  {TimelineInk.Sec(ms)}{RoundSuffix(ms)}";
 IEnumerable<TimelinePlayer> Involved(TimelineMarker m)=>new[]{m.Player,m.OtherPlayer}.Where(i=>i>=0&&i<players.Count).Distinct().Select(i=>players[i]);
 string Detail(TimelineMarker m)=>TimelineInk.SplitFlag(m.Label).Text;
 // one recorded-vs-inferred line for the players a card names (plus the marker label's own "[agent names inferred]" flag)
 string Basis(IEnumerable<TimelineMarker> ms){var list=ms.ToList();return TimelineInk.Basis(list.SelectMany(Involved).Distinct(),list.Any(m=>TimelineInk.SplitFlag(m.Label).Inferred))??"";}
 string[]? Describe(Point p)
 {
  if(p.X<0||p.Y<0||p.X>ActualWidth||p.Y>ActualHeight)return null;
  if(p.Y<RulerHeight)
  {
   if(InLoopZone(p)&&(p.X<HeaderWidth||LoopHandleAt(p)!=0))return LoopCard();
   if(p.Y>=WorkBarTop-3)return ["Render work area",$"{TimelineInk.Clock(WorkArea.StartMs)} – {TimelineInk.Clock(WorkArea.EndMs)}  ({WorkArea.DurationMs/1000d:0.###} s)","Drag a handle to trim · drag the bar to slide it · double-click to fit",$"{Keybinds.Describe(KeyAction.SetWorkAreaStart)} / {Keybinds.Describe(KeyAction.SetWorkAreaEnd)} set start / end at the playhead · right-click for options","End is exclusive"];
   return p.X<HeaderWidth?null:[When(Clamp(Ms(p.X))),"Click or drag to scrub"];
  }
  if(RowAt(p.Y) is not { } row)return null;if(row.Kind==Lane.Speed)return DescribeSpeed(p);
  if(p.X<HeaderWidth)return row.Kind switch
  {
   Lane.Moments=>[..new[]{"Moments",$"{moments.Length} highlights from the recorded kills, ultimates and spike events","Multi-kills, first bloods, clutches (derived), ult + kill (derived), headshot streaks, plants and defuses",selectedPlayer>=0?"Dimmed: other players' moments":"","Click a label to jump 2 s before it"}.Where(x=>x.Length>0)],
   Lane.Rounds=>["Rounds",$"{rounds.Count} rounds from recorded game-phase changes (phase meanings inferred)","Amber: spike planted · green: defused",..(rounds.Any(r=>r.WinnerArgb!=0)?new[]{"Bar colour: team that won the round"}:[])],
   Lane.Kills=>[SelectedHeaderForChecks,"Only this player's kills and deaths","Teal: kill · red: death",..(selectedPlayer>=0&&selectedPlayer<players.Count&&TimelineInk.Basis([players[selectedPlayer]]) is { } basis?new[]{basis,"Person names are not decoded"}:[])],
   Lane.MatchEvents=>["Match events",$"All {kills.Count(k=>k.Marker.Kind==MatchEventKind.Kill)} recorded kills; separate from the selected player's events","Tick colour = killer's team"],
   Lane.Player=>[players[row.Player].Label,$"{players[row.Player].Kills} kills · {players[row.Player].Deaths} deaths (whole match)",TimelineInk.AgentNote(players[row.Player]),TimelineInk.TeamNote(players[row.Player]),"Person names are not decoded","Click to select this player"],
   Lane.Coverage=>[coverageLabel??"","Solid: POV + weapon (first-person weapon rebuilt)","Hatched: POV camera only (weapon not rebuilt)","Empty: no POV (dead / between rounds)",PovBasis],
   Lane.Keys=>[$"{cameraLabel} · {keys.Count} keys","Click a key to select it · double-click to go to it · drag to retime · right-click for options"],
   Lane.Scene=>["Scene keys",$"{sceneLanes.Count} animated {(sceneLanes.Count==1?"property":"properties")} · {sceneLanes.Sum(l=>l.Keys.Count)} keys",SceneExpanded?"Click to collapse":sceneChoice is null?"Folded to fit the panel · click to show each property":"Click to show each property"],
   Lane.SceneProperty=>[..new[]{sceneLanes[row.Player].Label,$"{sceneLanes[row.Player].Keys.Count} keys · the first value holds before them and the last value holds after them",sceneLanes[row.Player].Gated?"Its switch is off: the keys have no effect":"","Click to show it in Properties"}.Where(s=>s.Length>0)],
   _=>null
  };
  switch(row.Kind)
  {
   case Lane.Moments:
   {
    var near=MomentsAt(p);if(near.Count==0)return null;
    if(near.Count==1){var m=near[0];return [..new[]{m.Title,m.Detail,m.EndMs>m.StartMs?$"{TimelineInk.Clock(m.StartMs)} – {TimelineInk.Clock(m.EndMs)}  ({TimelineInk.Sec(m.EndMs-m.StartMs)}){RoundSuffix(m.StartMs)}":When(m.StartMs),m.Basis,"Click to jump 2 s before · right-click for options"}.Where(x=>x.Length>0)];}
    return [$"{near.Count} moments here · zoom in to separate",..near.Take(6).Select(m=>$"{TimelineInk.Clock(m.StartMs)}  {m.Title}"),..(near.Count>6?new[]{$"+{near.Count-6} more"}:[])];
   }
   case Lane.Keys:{var i=KeyAt(p);if(i<0)return ["Campath keys","Drag to highlight multiple keys, then Delete · Ctrl+Z restores them","Shift/Ctrl adds to the selection · click empty space to scrub · use the ruler to drag-scrub"];var k=keys[i];return [$"Key {i+1} · {TimelineInk.Sec(k.TimeMs)}",$"FOV {k.Fov.ToString("0.#",TimelineInk.Inv)}°{(k.Cut?" · hard cut (older take)":"")}","Click to select · Shift/Ctrl-click to add or remove · drag to retime this key · double-click to go to it","Drag empty space in this lane to highlight keys, then Delete · Ctrl+Z restores them"];}
   case Lane.Scene:
   {
    var (hit,_,t)=SceneKeyAt(p);if(!hit)return null;var at=sceneLanes.Where(l=>l.Keys.Any(k=>k.TimeMs==t)).ToList();
    return [$"Scene keys · {TimelineInk.Clock(t)}",..at.Take(6).Select(l=>$"{l.Label}  {l.Keys.First(k=>k.TimeMs==t).Value}"),..(at.Count>6?new[]{$"+{at.Count-6} more"}:[]),"Click to jump · drag to retime them all · right-click for options"];
   }
   case Lane.SceneProperty:
   {
    var (hit,id,t)=SceneKeyAt(p);if(!hit)return null;var lane=sceneLanes.First(l=>l.Id==id);var i=lane.Keys.ToList().FindIndex(k=>k.TimeMs==t);var key=lane.Keys[i];
    return [..new[]{$"{lane.Label} · key {i+1} of {lane.Keys.Count}",$"{TimelineInk.Clock(t)}  ·  {key.Value}  ·  {SceneKeyEase.Label(key.Ease)}",lane.Keys.Count==1?"One key: add another to animate":"",lane.Gated?"Its switch is off: the keys have no effect":"","Click to jump · drag to retime · right-click for options"}.Where(s=>s.Length>0)];
   }
   case Lane.Kills or Lane.MatchEvents or Lane.Rounds or Lane.Player:
   {
    var near=MarkersNear(p);
    string EventHead(TimelineMarker marker)=>row.Kind==Lane.Kills?SelectedHead(marker):Head(marker);
    if(near.Count==1){var m=near[0];return [..new[]{EventHead(m),Detail(m),When(m.TimeMs),Basis(near),"Click to jump here"}.Where(s=>s.Length>0)];}
    if(near.Count>1)return [..new[]{$"{near.Count} events here · zoom in to separate"}.Concat(near.Take(5).Select(m=>$"{TimelineInk.Clock(m.TimeMs)}  {EventHead(m)}{(Detail(m).Length>0?" ("+Detail(m)+")":"")}")).Concat(near.Count>5?[$"+{near.Count-5} more"]:[]).Append(Basis(near)).Where(s=>s.Length>0)];
    var ms=Ms(p.X);
    if(row.Kind==Lane.Rounds&&rounds.FirstOrDefault(r=>r.StartMs<=ms&&ms<=r.EndMs) is { } round)return [$"Round {round.Number}",$"{TimelineInk.Clock(round.StartMs)} – {TimelineInk.Clock(round.EndMs)}  ({TimelineInk.Clock(round.EndMs-round.StartMs,false)})",..round.Facts,"Double-click to fit this round"];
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
 const double ClickSlop=3;Gesture gesture;int gestureIndex=-1;string? gestureKey;TimelineMarker? gestureMarker;TimelineMoment? gestureMoment,contextMoment;long? loopDownIn,loopDownOut;Point downAt;double panView0,panView1;bool panMoved,panWorkArea;long dragMs;HoverCard? hover;
 Point Pos(MouseEventArgs e){var p=PointerForChecks?.Invoke()??e.GetPosition(this);return p.Y>=VerticalViewOffset&&p.Y<VerticalViewOffset+RulerHeight?new(p.X,p.Y-VerticalViewOffset):p;}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){if(LeftDown(Pos(e),e.ClickCount))e.Handled=true;}
 bool LeftDown(Point p,int clicks)
 {
  if(gesture!=Gesture.None)return true;hover=null;
  if(LoopHandleAt(p) is var lh&&lh!=0)
  {
   if(lh==3&&clicks==2&&Loop is { } fit){Fit(fit.StartMs,fit.EndMs);return true;}
   downAt=p;gesture=lh==1?Gesture.LoopStart:lh==2?Gesture.LoopEnd:Gesture.LoopMove;loopDownIn=loopIn;loopDownOut=loopOut;Cursor=lh==3?Cursors.SizeAll:Cursors.SizeWE;if(PointerForChecks is null)CaptureMouse();InvalidateVisual();return true;
  }
  if(WorkHandleAt(p) is var handle&&handle!=0)
  {
   if(handle==3&&clicks==2){Fit(WorkArea.StartMs,WorkArea.EndMs);return true;}
   downAt=p;gesture=handle==1?Gesture.WorkStart:handle==2?Gesture.WorkEnd:Gesture.WorkMove;workDown=WorkArea;workDownRaw=workArea;BeginCancellable();Cursor=handle==3?Cursors.SizeAll:Cursors.SizeWE;if(PointerForChecks is null)CaptureMouse();InvalidateVisual();return true;
  }
  if(p.X<HeaderWidth)
  {
   // header clicks act on the first click only, so a double-click toggles / selects once
   if(RowAt(p.Y) is {Kind:Lane.Player} row){if(clicks<2){SelectedPlayer=row.Player;PlayerSelected?.Invoke(row.Player);}return true;}
   if(InLoopZone(p)){if(clicks<2)ToggleLoop();return true;}
   if(RowAt(p.Y) is {Kind:Lane.Scene}){if(clicks<2)SceneExpanded=!SceneExpanded;return true;}
   if(RowAt(p.Y) is {Kind:Lane.SceneProperty} sceneRow){if(clicks<2)ScenePropertyClicked?.Invoke(sceneLanes[sceneRow.Player].Id);return true;}
   RenderOverlay();return false;
  }
  if(SpeedDown(p,clicks))return true;
  if(clicks==2&&SceneKeyAt(p) is {Hit:true} seek){SceneKeyClicked?.Invoke(seek.TimeMs);return true;}
  // a click on a key selects it (KeyClicked on release); the second click of a double-click on a key goes to it instead of fitting the view
  var doubleKey=clicks==2?KeyAt(p):-1;if(doubleKey>=0){KeyDoubleClicked?.Invoke(doubleKey);return true;}
  if(clicks==2){FitAt(p);return true;}
  downAt=p;keyDownModifiers=SelectionModifiers;var key=KeyAt(p);var scene=SceneKeyAt(p);
  if(key>=0){gesture=Gesture.PendingKey;gestureIndex=key;gestureKey=keys[key].Id;dragMs=keys[key].TimeMs;}
  else if(MomentsAt(p) is {Count:>0} hit){gesture=Gesture.PendingMoment;gestureMoment=hit[0];}
  else if(scene.Hit)
  {
   ClearKeySelection();var items=SceneItems(scene.Id,scene.TimeMs).ToArray();var adding=(SelectionModifiers&(ModifierKeys.Shift|ModifierKeys.Control))!=0;
   if(adding&&items.All(sceneSelection.Contains))foreach(var item in items)sceneSelection.Remove(item);else{if(!adding&&!items.All(sceneSelection.Contains))sceneSelection.Clear();foreach(var item in items)sceneSelection.Add(item);}
   gesture=Gesture.PendingScene;gestureScene=scene.Id;sceneFrom=dragMs=scene.TimeMs;InvalidateVisual();
  }
  else if(MarkersNear(p) is {Count:>0} near){gesture=Gesture.PendingMarker;gestureMarker=near[0];}
  else if(RowAt(p.Y) is {Kind:Lane.Keys or Lane.Scene or Lane.SceneProperty} selectionRow)
  {
   marqueeCamera=selectionRow.Kind==Lane.Keys;marqueeAdding=(SelectionModifiers&(ModifierKeys.Shift|ModifierKeys.Control))!=0;
   if(!marqueeCamera){ClearKeySelection();if(!marqueeAdding)ClearSceneSelection();}
   gesture=Gesture.Marquee;marqueeTo=p;marqueeMoved=false;Cursor=Cursors.Cross;DragCancel.Begin(this,CancelDrag);
  }
  else BeginScrub(p);
  if(PointerForChecks is null)CaptureMouse();RenderOverlay();return true;
 }
 ReplayWorkArea workDown=new(0,1);ReplayWorkArea? workDownRaw;bool swallowRightUp;
 // Right-click or Esc during a key or work-area drag: the keys stay where they were and the work area goes back; nothing is committed.
 // DragCancelled only ever follows this gesture's own DragStarted (the studio restores the saved/unsaved state it noted there), so a
 // press that has not moved yet (PendingKey/PendingScene: nothing changed, nothing noted) is never reported as a cancelled drag.
 public event Action? DragStarted,DragCancelled;bool cancellable;
 void BeginCancellable(){cancellable=true;DragCancel.Begin(this,CancelDrag);DragStarted?.Invoke();}
 internal bool CancelDrag()
 {
  if(gesture==Gesture.Marquee){EndGesture();InvalidateVisual();return true;}
  if(!cancellable)return false;var work=gesture is Gesture.WorkStart or Gesture.WorkEnd or Gesture.WorkMove;var restore=workDownRaw;EndGesture();if(work&&workArea!=restore)SetWorkArea(restore,true);DragCancelled?.Invoke();return true;
 }
 // A press held at p (not released, not moved), and a right-click there, through the same paths as the mouse.
 internal bool PressForChecks(Point p)=>WithPointer(p,()=>LeftDown(p,1));
 internal bool ClickForChecks(Point p,int clicks=1)=>WithPointer(p,()=>{var down=LeftDown(p,clicks);LeftUp(p);return down;});
 internal string? HoverForChecks(Point p)=>Describe(p) is { } lines?string.Join('\n',lines):null;
 internal bool RightClickForChecks(Point p)=>WithPointer(p,()=>RightDown(p)&&RightUp());
 internal bool PressPendingForChecks=>gesture is Gesture.PendingKey or Gesture.PendingScene;
 bool WithPointer(Point p,Func<bool> f){var saved=PointerForChecks;PointerForChecks=()=>p;try{return f();}finally{PointerForChecks=saved;}}
 // A scene key drag held at a time (released with LeftUpForChecks, or cancelled).
 internal void HoldSceneDragForChecks(string? id,long from,long to){gesture=Gesture.DragScene;gestureScene=id;sceneFrom=from;dragMs=to;BeginCancellable();InvalidateVisual();}
 internal bool LeftUpForChecks(long ms){var saved=PointerForChecks;var x=X(ms);PointerForChecks=()=>new Point(x,0);try{return LeftUp(new Point(x,0));}finally{PointerForChecks=saved;}}
 internal bool DraggingForChecks=>gesture!=Gesture.None;
 // Presses the work area's start handle and drags it to toMs without releasing.
 internal void HoldWorkStartForChecks(long toMs){var y=WorkBarTop+WorkBarHeight/2;var x=X(WorkArea.StartMs);var saved=PointerForChecks;PointerForChecks=()=>new Point(x,y);try{LeftDown(new Point(x,y),1);}finally{PointerForChecks=saved;}if(gesture==Gesture.WorkStart)SetWorkAreaStart(toMs);}
 // Slides the whole work area, keeping its duration; it stops at the replay ends. Snaps either end to the playhead when close.
 void MoveWorkArea(double x)
 {
  var duration=workDown.EndMs-workDown.StartMs;var delta=(x-downAt.X)/Width2*(ViewEnd-ViewStart);var start=(long)Math.Round(Math.Clamp(workDown.StartMs+delta,Min,Max-duration));
  if(Math.Abs(X(start)-X(playhead))<=5&&playhead+duration<=Max)start=playhead;else if(Math.Abs(X(start+duration)-X(playhead))<=5&&playhead-duration>=Min)start=playhead-duration;
  SetWorkArea(new ReplayWorkArea(start,start+duration),true);
 }
 // Slides the whole loop, keeping its length (snaps to the playhead like the work area).
 void MoveLoop(double x)
 {
  if(loopDownIn is not { } s0||loopDownOut is not { } e0)return;var duration=e0-s0;var delta=(x-downAt.X)/Width2*(ViewEnd-ViewStart);var start=(long)Math.Round(Math.Clamp(s0+delta,Min,Max-duration));
  if(Math.Abs(X(start)-X(playhead))<=5&&playhead+duration<=Max)start=playhead;else if(Math.Abs(X(start+duration)-X(playhead))<=5&&playhead-duration>=Min)start=playhead-duration;
  SetLoopRange(new ReplayWorkArea(start,start+duration),null,false);
 }
 // A handle drag: with both marks it is an atomic range edit (crossing the other mark swaps their roles, at least MinMs apart);
 // a lone mark just moves.
 void DragLoopMark(bool isIn,long ms)
 {
  var other=isIn?loopDownOut:loopDownIn;
  if(other is { } o)SetLoopRange(new ReplayWorkArea(Math.Min(ms,o),Math.Max(ms,o)),null,false);else SetMarks(isIn?ms:null,isIn?null:ms,loopEnabled,true);
 }
 internal void DragLoopForChecks(double fromX,double toX){var saved=PointerForChecks;var y=LoopBarTop+LoopBarHeight/2;PointerForChecks=()=>new Point(fromX,y);LeftDown(new Point(fromX,y),1);PointerForChecks=()=>new Point(toX,y);LeftUp(new Point(toX,y));PointerForChecks=saved;}
 internal static double LoopBarYForChecks=>LoopBarTop+LoopBarHeight/2;
 internal void DragWorkAreaForChecks(double fromX,double toX){var saved=PointerForChecks;var y=WorkBarTop+WorkBarHeight/2;PointerForChecks=()=>new Point(fromX,y);LeftDown(new Point(fromX,y),1);PointerForChecks=()=>new Point(toX,y);LeftUp(new Point(toX,y));PointerForChecks=saved;}
 internal static double WorkBarYForChecks=>WorkBarTop+WorkBarHeight/2;
 // A dragged edge or key catches on what is already there: the playhead first, then kills, the spike, keys, the work area and rounds.
 // Left Alt lets it go anywhere.
 const double SnapPx=5;
 long DragTime(double x)
 {
  var ms=Clamp(Ms(x));if(PointerForChecks is null&&Keyboard.IsKeyDown(Key.LeftAlt))return ms;bool Near(long t)=>t>=Min&&t<=Max&&Math.Abs(X(t)-x)<=SnapPx;if(Near(playhead))return playhead;
  long? best=null;foreach(var t in SnapTimes())if(Near(t)&&(best is not { } b||Math.Abs(X(t)-x)<Math.Abs(X(b)-x)))best=t;return best??ms;
 }
 IEnumerable<long> SnapTimes()
 {
  foreach(var k in kills)yield return k.Marker.TimeMs;foreach(var m in spikes)yield return m.TimeMs;foreach(var r in rounds)yield return r.StartMs;
  if(gesture is not (Gesture.WorkStart or Gesture.WorkEnd or Gesture.WorkMove)&&WorkArea is { } area){yield return area.StartMs;yield return area.EndMs;}
  foreach(var k in keys)if(k.Id!=gestureKey&&!(DraggingSelection&&keySelection.Contains(k.Id)))yield return k.TimeMs;
  foreach(var lane in sceneLanes)foreach(var k in lane.Keys)if(gesture!=Gesture.DragScene||k.TimeMs!=sceneFrom&&!sceneSelection.Contains((lane.Id,k.TimeMs)))yield return k.TimeMs;
 }
 readonly DispatcherTimer scrubPanTimer;long scrubPanStamp;
 void ScrubAt(Point p)=>Scrub?.Invoke(Clamp(Ms(Math.Clamp(p.X,HeaderWidth,HeaderWidth+Width2))));
 void BeginScrub(Point p)
 {
  gesture=Gesture.Scrub;Cursor=Cursors.Arrow;scrubPanStamp=Stopwatch.GetTimestamp();ScrubAt(p);scrubPanTimer.Start();
 }
 // Continue panning while a captured scrubber is held against either visible track edge, even
 // when the pointer stops moving. The rate scales with the zoom; the scrollbar follows ViewChanged.
 void ScrubPanTick(object? sender,EventArgs e)
 {
  if(gesture!=Gesture.Scrub||!IsEnabled||PointerForChecks is null&&(!IsMouseCaptured||Mouse.LeftButton!=MouseButtonState.Pressed)){EndGesture();return;}
  var now=Stopwatch.GetTimestamp();var seconds=Math.Min(.1,Stopwatch.GetElapsedTime(scrubPanStamp,now).TotalSeconds);scrubPanStamp=now;
  var p=PointerForChecks?.Invoke()??Mouse.GetPosition(this);var edge=Math.Min(32,Width2*.2);var right=HeaderWidth+Width2;
  var rate=p.X<HeaderWidth+edge?-Math.Clamp((HeaderWidth+edge-p.X)/edge,0,1):p.X>right-edge?Math.Clamp((p.X-right+edge)/edge,0,1):0;
  if(rate==0)return;var previous=ViewStart;ScrollViewTo(ViewStart+rate*(ViewEnd-ViewStart)*.75*seconds);if(ViewStart!=previous)ScrubAt(p);
 }
 protected override void OnMouseMove(MouseEventArgs e)
 {
  var p=Pos(e);
  if(gesture!=Gesture.None&&PointerForChecks is null&&(gesture==Gesture.Pan?e.RightButton:e.LeftButton)!=MouseButtonState.Pressed){EndGesture();}
  switch(gesture)
  {
   // a key or marker press moved up to ClickSlop (3 px) is still a click
   case Gesture.PendingKey when Math.Abs(p.X-downAt.X)>ClickSlop:gesture=Gesture.DragKey;if(!DraggingSelection)SelectCameraKey(GestureKey());BeginCancellable();dragMs=DragTime(p.X);Cursor=Cursors.SizeWE;InvalidateVisual();break;
   case Gesture.DragKey:dragMs=DragTime(p.X);RenderOverlay();break;
   case Gesture.PendingSpeed or Gesture.DragSpeed:DragSpeed(p);break;
   case Gesture.PendingScene when Math.Abs(p.X-downAt.X)>ClickSlop:gesture=Gesture.DragScene;BeginCancellable();dragMs=DragTime(p.X);Cursor=Cursors.SizeWE;InvalidateVisual();break;
   case Gesture.DragScene:dragMs=DragTime(p.X);RenderOverlay();break;
   case Gesture.Marquee:marqueeTo=p;if(Math.Abs(p.X-downAt.X)>ClickSlop||Math.Abs(p.Y-downAt.Y)>ClickSlop)marqueeMoved=true;InvalidateVisual();RenderOverlay();break;
   case Gesture.WorkStart:SetWorkAreaStart(DragTime(p.X));Cursor=Cursors.SizeWE;break;
   case Gesture.WorkEnd:SetWorkAreaEnd(DragTime(p.X));Cursor=Cursors.SizeWE;break;
   case Gesture.WorkMove:MoveWorkArea(p.X);break;
   case Gesture.LoopStart:DragLoopMark(true,DragTime(p.X));Cursor=Cursors.SizeWE;break;
   case Gesture.LoopEnd:DragLoopMark(false,DragTime(p.X));Cursor=Cursors.SizeWE;break;
   case Gesture.LoopMove:MoveLoop(p.X);break;
   case Gesture.PendingMoment when Math.Abs(p.X-downAt.X)>ClickSlop:gestureMoment=null;BeginScrub(p);break;
   case Gesture.PendingMarker when Math.Abs(p.X-downAt.X)>ClickSlop:gestureMarker=null;BeginScrub(p);break;
   case Gesture.Scrub:Cursor=Cursors.Arrow;ScrubAt(p);break;
   case Gesture.Pan:
   {
    var dx=p.X-downAt.X;if(Math.Abs(dx)>ClickSlop)panMoved=true;var d=dx/Width2*(panView1-panView0);var a=panView0-d;var b=panView1-d;if(a<Min){b+=Min-a;a=Min;}if(b>Max){a-=b-Max;b=Max;}
    ViewStart=Math.Max(Min,a);ViewEnd=Math.Min(Max,b);selectedLabelHits.Clear();ViewChanged?.Invoke();InvalidateVisual();break;
   }
   case Gesture.None:
   {
    var lines=Describe(p);var at=p.Y<RulerHeight?new Point(p.X,p.Y+VerticalViewOffset):p;hover=lines is null?null:new(at,lines);RenderOverlay();
    Cursor=CursorAt(p);break;
   }
  }
 }
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(LeftUp(Pos(e)))e.Handled=true;}
 bool LeftUp(Point p)
 {
  var g=gesture;if(g is Gesture.None or Gesture.Pan)return false;if(g is Gesture.DragKey or Gesture.DragScene)dragMs=DragTime(p.X);var sceneId=gestureScene;var from=sceneFrom;
  if(g==Gesture.WorkStart)SetWorkAreaStart(DragTime(p.X));else if(g==Gesture.WorkEnd)SetWorkAreaEnd(DragTime(p.X));else if(g==Gesture.WorkMove)MoveWorkArea(p.X);
  else if(g==Gesture.LoopStart)DragLoopMark(true,DragTime(p.X));else if(g==Gesture.LoopEnd)DragLoopMark(false,DragTime(p.X));else if(g==Gesture.LoopMove)MoveLoop(p.X);
  if(g==Gesture.Marquee&&(Math.Abs(p.X-downAt.X)>ClickSlop||Math.Abs(p.Y-downAt.Y)>ClickSlop))marqueeMoved=true;
  var cameraBox=g==Gesture.Marquee&&marqueeCamera;var boxed=g==Gesture.Marquee&&marqueeMoved;if(boxed){marqueeTo=p;SelectMarquee();}
  if(cameraBox&&!boxed&&!marqueeAdding){keySelection.Clear();selected=-1;ClearSceneSelection();}
  var scrubTo=g==Gesture.Marquee&&!marqueeMoved?Clamp(Ms(p.X)):(long?)null;
  if(g==Gesture.DragSpeed)DragSpeed(p);var speedCurve=speedShown;var speedFreezes=freezeShown;
  var index=GestureKey();var marker=gestureMarker;var moment=gestureMoment;var ms=dragMs;var together=DraggingSelection;EndGesture();if(g==Gesture.DragSpeed){FinishSpeedDrag(speedCurve,speedFreezes);return true;}if(cameraBox){InvalidateVisual();KeySelectionChanged?.Invoke();}if(scrubTo is { } tap)Scrub?.Invoke(tap);if(g is Gesture.LoopStart or Gesture.LoopEnd or Gesture.LoopMove){InvalidateVisual();if(ActiveLoop is not null)LoopArmed?.Invoke();}
  if(g==Gesture.PendingKey&&index>=0){SelectCameraKey(index,(keyDownModifiers&(ModifierKeys.Shift|ModifierKeys.Control))!=0);if(keySelection.Contains(keys[index].Id))KeyClicked?.Invoke(index);}
  else if(g==Gesture.DragKey&&index>=0&&ms!=keys[index].TimeMs){if(together)KeysMoved?.Invoke([..keySelection],ms-keys[index].TimeMs);else KeyMoved?.Invoke(index,ms);}
  else if(g==Gesture.PendingMarker&&marker is not null)MarkerClicked?.Invoke(marker);
  else if(g==Gesture.PendingMoment&&moment is not null)MomentClicked?.Invoke(moment);
  else if(g==Gesture.DragScene&&ms!=from)
  {
   if(sceneSelection.Count>0&&SceneItems(sceneId,from).All(sceneSelection.Contains)){var moving=sceneSelection.ToArray();var delta=ms-from;sceneSelection.Clear();foreach(var k in moving)sceneSelection.Add((k.Id,k.Time+delta));SceneKeysMoved?.Invoke(moving,delta);}
   else SceneKeyMoved?.Invoke(sceneId,from,ms);
  }
  return true;
 }
 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){if(RightDown(Pos(e)))e.Handled=true;}
 Point? rightHeader;
 bool RightDown(Point p)
 {
  if(CancelDrag()){swallowRightUp=true;return true;}
  // a key press that has not moved yet is withdrawn: its release no longer clicks the key; nothing changed, so nothing is reported
  if(gesture is Gesture.PendingKey or Gesture.PendingScene or Gesture.PendingSpeed){EndGesture();swallowRightUp=true;return true;}
  if(p.X<HeaderWidth&&p.Y<RulerHeight){rightHeader=p;swallowRightUp=false;return true;}
  rightHeader=null;contextMoment=MomentsAt(p).FirstOrDefault();swallowRightUp=false;panWorkArea=p.Y<RulerHeight&&p.X>=HeaderWidth;if(p.X<HeaderWidth&&!panWorkArea||gesture!=Gesture.None)return false;
  hover=null;gesture=Gesture.Pan;downAt=p;panView0=ViewStart;panView1=ViewEnd;panMoved=false;gestureIndex=KeyAt(p);gestureKey=gestureIndex>=0?keys[gestureIndex].Id:null;var scene=SceneKeyAt(p);sceneRightHit=scene.Hit;sceneRightId=scene.Id;sceneRightTime=scene.TimeMs;Cursor=Cursors.ScrollWE;if(PointerForChecks is null)CaptureMouse();RenderOverlay();return true;
 }
 protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){if(RightUp())e.Handled=true;}
 bool RightUp()
 {
  if(swallowRightUp){swallowRightUp=false;return true;}
  if(rightHeader is { } hp){rightHeader=null;if(InLoopZone(hp))OpenLoopMenu(null);else if(hp.Y>=WorkBarTop-5)OpenWorkAreaMenu(null);return true;}
  if(gesture!=Gesture.Pan)return false;var key=GestureKey();var moved=panMoved;var work=panWorkArea;var at=Clamp(Ms(Math.Max(HeaderWidth,downAt.X)));var scene=sceneRightHit;var moment=contextMoment;var loopMenu=InLoopZone(downAt);var speedMenu=moved?null:SpeedMenu(downAt);EndGesture();if(speedMenu is not null)Show(speedMenu);else if(!moved&&key>=0)KeyContext?.Invoke(key);else if(!moved&&scene)SceneKeyContext?.Invoke(sceneRightId,sceneRightTime);else if(!moved&&moment is not null)MomentContext?.Invoke(moment);else if(!moved&&work){if(loopMenu)OpenLoopMenu(at);else OpenWorkAreaMenu(at);}return true;
 }
 void OpenWorkAreaMenu(long? at)
 {
  var menu=new ContextMenu{PlacementTarget=this};void Add(string title,Action action,bool enabled=true,string? tip=null){var item=new MenuItem{Header=title,IsEnabled=enabled,ToolTip=tip};item.Click+=(s,e)=>action();menu.Items.Add(item);}
  if(at is { } here){Add($"Set start here ({TimelineInk.Clock(here)})",()=>SetWorkAreaStart(here));Add($"Set end here ({TimelineInk.Clock(here)})",()=>SetWorkAreaEnd(here));menu.Items.Add(new Separator());}
  Add("Set start at playhead  "+Keybinds.Describe(KeyAction.SetWorkAreaStart),()=>SetWorkAreaStart(playhead));Add("Set end at playhead  "+Keybinds.Describe(KeyAction.SetWorkAreaEnd),()=>SetWorkAreaEnd(playhead));Add("Fit work area",()=>Fit(WorkArea.StartMs,WorkArea.EndMs));Add("Whole replay",ResetWorkArea);
  menu.Items.Add(new Separator());Add("Work area to loop",()=>WorkAreaToLoop(),Loop is not null,WorkAreaToLoopTip);Add("Loop to work area",LoopToWorkArea,true,LoopToWorkAreaTip);
  menu.Items.Add(new Separator());AddSpeedCommands(menu,at??playhead);Show(menu);
 }
 // Checks inspect a menu instead of opening it (off-screen popups would still need a desktop).
 internal Action<ContextMenu>? MenuForChecks {get;set;}
 void Show(ContextMenu menu){if(MenuForChecks is { } hook)hook(menu);else menu.IsOpen=true;}
 const string LoopToWorkAreaTip="The loop takes the render work area's range (on / off unchanged)",WorkAreaToLoopTip="The render work area takes the loop's range";
 internal void OpenLoopMenuForChecks(long at)=>OpenLoopMenu(at);internal void OpenWorkAreaMenuForChecks(long at)=>OpenWorkAreaMenu(at);
 // The loop's commands; also shown by the studio's Loop button (at = null: no "here" items).
 internal ContextMenu LoopMenu(long? at)
 {
  var menu=new ContextMenu{PlacementTarget=this};void Add(string title,Action action,string gesture="",bool enabled=true,string? tip=null){var item=new MenuItem{Header=title,InputGestureText=gesture,IsEnabled=enabled,ToolTip=tip};item.Click+=(s,e)=>action();menu.Items.Add(item);}
  var toggle=new MenuItem{Header="Loop playback",IsCheckable=true,IsChecked=LoopEnabled,InputGestureText=Keybinds.Describe(KeyAction.ToggleLoop)};toggle.Click+=(s,e)=>ToggleLoop();menu.Items.Add(toggle);menu.Items.Add(new Separator());
  if(at is { } here){Add($"Set loop in here ({TimelineInk.Clock(here)})",()=>SetLoopIn(here));Add($"Set loop out here ({TimelineInk.Clock(here)})",()=>SetLoopOut(here));menu.Items.Add(new Separator());}
  Add("Loop in at playhead",()=>SetLoopIn(playhead),Keybinds.Describe(KeyAction.SetLoopIn));Add("Loop out at playhead",()=>SetLoopOut(playhead),Keybinds.Describe(KeyAction.SetLoopOut));menu.Items.Add(new Separator());
  Add("Loop to work area",LoopToWorkArea,"",true,LoopToWorkAreaTip);Add("Work area to loop",()=>WorkAreaToLoop(),"",Loop is not null,WorkAreaToLoopTip);Add("Fit loop",()=>{if(Loop is { } l)Fit(l.StartMs,l.EndMs);},"",Loop is not null);Add("Clear loop",ClearLoop,"",LoopState is not null);
  return menu;
 }
 void OpenLoopMenu(long? at)=>Show(LoopMenu(at));
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(gesture!=Gesture.None&&PointerForChecks is null)EndGesture();}
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(gesture==Gesture.None&&hover is not null){hover=null;RenderOverlay();}}
 void EndGesture(){scrubPanTimer.Stop();var redraw=gesture is Gesture.DragKey or Gesture.DragScene or Gesture.Marquee or Gesture.DragSpeed;DragCancel.End(this);DropSpeed();cancellable=false;gesture=Gesture.None;gestureMarker=null;gestureMoment=null;contextMoment=null;gestureIndex=-1;gestureKey=null;gestureScene=null;sceneRightHit=false;panWorkArea=false;Cursor=Cursors.Arrow;if(IsMouseCaptured)ReleaseMouseCapture();if(redraw)InvalidateVisual();RenderOverlay();}
 protected override void OnMouseWheel(MouseWheelEventArgs e){Zoom(Pos(e),e.Delta);e.Handled=true;}
 void Zoom(Point p,int delta)
 {
  if(delta==0||ViewEnd<=ViewStart||Max-Min<=100)return;var px=X(playhead);var at=Math.Abs(p.X-px)<=8&&playhead>=ViewStart&&playhead<=ViewEnd?playhead:Math.Clamp(Ms(Math.Max(HeaderWidth,p.X)),ViewStart,ViewEnd);
  var span=Math.Clamp((ViewEnd-ViewStart)*Math.Pow(1.25,-delta/120d),100,Max-Min);
  var a=at-(at-ViewStart)/(ViewEnd-ViewStart)*span;var b=a+span;if(a<Min){b+=Min-a;a=Min;}if(b>Max){a-=b-Max;b=Max;}ViewStart=Math.Max(Min,a);ViewEnd=Math.Min(Max,b);ViewChanged?.Invoke();
  selectedLabelHits.Clear();if(hover is not null){var lines=Describe(p);hover=lines is null?null:new(p,lines);}InvalidateVisual();
 }
 // double-click: keys row -> the keys; a round (any row) -> that round; a POV band -> that band; again on a fitted target -> whole range
 void FitAt(Point p)
 {
  var row=RowAt(p.Y);var ms=Ms(p.X);(double A,double B) target=(Min,Max);
  if(row is {Kind:Lane.Moments}&&MomentsAt(p).FirstOrDefault() is { } fm)target=(fm.StartMs-2000,fm.EndMs+2000);
  else if(row is {Kind:Lane.Keys}&&keys.Count>0)target=keys.Count>1?(keys[0].TimeMs,keys[^1].TimeMs):(keys[0].TimeMs-2000,keys[0].TimeMs+2000);
  else if(row is {Kind:Lane.Scene or Lane.SceneProperty}&&sceneTimes.Length>0)target=sceneTimes.Length>1?(sceneTimes[0],sceneTimes[^1]):(sceneTimes[0]-2000,sceneTimes[0]+2000);
  else if(row is {Kind:Lane.Coverage}&&bands.FirstOrDefault(b=>b.Kind!=PovKind.None&&b.StartMs<=ms&&ms<=b.EndMs) is { } band)target=(band.StartMs,band.EndMs);
  else if(rounds.FirstOrDefault(r=>r.StartMs<=ms&&ms<=r.EndMs) is { } round)target=(round.StartMs,round.EndMs);
  var v=FitView(target.A,target.B);if(Math.Abs(v.Start-ViewStart)<1&&Math.Abs(v.End-ViewEnd)<1)v=FitView(Min,Max);(ViewStart,ViewEnd)=v;hover=null;selectedLabelHits.Clear();ViewChanged?.Invoke();InvalidateVisual();
 }
}
