using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;
// --verify-loop-moments <new-dir>: the playback loop, the Moments finder and next / previous kill or event navigation.
// CPU: every moment against an independent recount of the pinned match data (multi-kills against the recorded per-kill MultikillLevel,
// wallbangs against the recorded wall-penetration flag, read straight from the hashed JSON); loop in/out/wrap rules; the timeline's loop bar,
// ruler header and Moments lane (labels and dots) through routed pointer events and its menus; project round trip (no Loop member unless a
// loop is set). GPU: the real studio off-screen (sandboxed store and keybinds) with routed key events, real playback wrapping at the out
// point, a scrub drag and Play cinematic never fought by the loop, Moments hidden/collapsed by default, the optional timeline showing Moments and Keys at 1600x930 and
// 1904x1041, Outliner Moments double-click and context actions, timeline label clicks, filters, navigation, save/reopen, and screenshots.
static class LoopMomentsVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static MenuItem Item(ContextMenu menu,string header)=>menu.Items.OfType<MenuItem>().FirstOrDefault(i=>(i.Header as string)==header)??throw new InvalidOperationException("Menu item missing: "+header+" (have: "+string.Join(", ",menu.Items.OfType<MenuItem>().Select(i=>i.Header))+")");
 static void Click(MenuItem item)=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Loop / moments verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   // ---- 1. Moments finder vs an independent recount of the pinned data
   var match=MatchData.LoadBundled();var moments=MatchMoments.Find(match);int P(int guid)=>match.IndexOfGuid(guid);
   Require(moments.Select((m,i)=>m.Id==i).All(x=>x)&&moments.Zip(moments.Skip(1)).All(z=>z.First.StartMs<=z.Second.StartMs)&&moments.All(m=>m.StartMs<=m.EndMs&&m.StartMs>=0&&m.EndMs<=match.DurationMs),"Moments are in time order with ids 0..n-1 and spans inside the replay");
   stats["Moments"]=moments.GroupBy(m=>m.Kind).ToDictionary(g=>g.Key.ToString(),g=>g.Count());stats["MomentList"]=moments.Select(m=>new{m.Id,Kind=m.Kind.ToString(),m.Badge,m.Title,m.StartMs,m.EndMs,m.Round,m.Derived,m.Detail,m.Basis}).ToArray();
   // Independent of the finder's per-round grouping: the recorded per-kill fields (MulticastNotifyKilledEnemy MultikillLevel, the fatal damage's
   // bIsWallPenetration, the builder's round) read straight from the hashed JSON that MatchData loads.
   var rawPath=Path.Combine(MatchData.DataDirectory,"match-data.json");Require(ProjectSession.Hash(rawPath)==MatchData.MatchDataSha256,"The raw match-data.json read here is the pinned file MatchData loads (dc84d577...)");
   (long Time,int Killer,int Victim,int Round,int Level,bool Wallbang)[] rawKills;
   using(var raw=JsonDocument.Parse(File.ReadAllBytes(rawPath)))rawKills=[..raw.RootElement.GetProperty("kills").EnumerateArray().Select(k=>(k.GetProperty("time_ms").GetInt64(),k.GetProperty("killer").GetInt32(),k.GetProperty("victim").GetInt32(),k.GetProperty("round").GetInt32(),k.GetProperty("multikill_level").GetInt32(),k.GetProperty("wallbang").GetBoolean()))];
   var recordedMulti=rawKills.GroupBy(k=>(k.Round,k.Killer)).Select(g=>(Round:g.Key.Round,Player:g.Key.Killer,Count:g.Max(k=>k.Level))).Where(x=>x.Count>=2).OrderBy(x=>x).ToArray();
   var foundMulti=moments.Where(m=>m.Kind==MomentKind.MultiKill).Select(m=>(m.Round,m.Player,m.Count)).OrderBy(x=>x).ToArray();
   Require(rawKills.Length==70&&rawKills.GroupBy(k=>(k.Round,k.Killer)).All(g=>g.OrderBy(k=>k.Time).Select(k=>k.Level).SequenceEqual(Enumerable.Range(1,g.Count()))),"The recorded MultikillLevel counts each player's kills within a recorded round 1, 2, 3 ... (all 70 kills)");
   Require(foundMulti.SequenceEqual(recordedMulti)&&foundMulti.All(x=>x.Count<5),$"Multi-kills equal the recorded MultikillLevel per player and round: {recordedMulti.Count(x=>x.Count==2)} × 2K, {recordedMulti.Count(x=>x.Count==3)} × 3K, {recordedMulti.Count(x=>x.Count==4)} × 4K, no ACE");
   stats["MultiKillsRecorded"]=recordedMulti.GroupBy(x=>x.Count).OrderBy(g=>g.Key).ToDictionary(g=>g.Key+"K",g=>g.Count());
   var iso4k=moments.Single(m=>m.Kind==MomentKind.MultiKill&&m.Count==4);Require(iso4k.Player==P(1204)&&iso4k.Round==4&&iso4k.Badge=="4K"&&iso4k.Title=="Iso · 4K","The one 4K is Iso #1204 in round 4");
   var fbs=moments.Where(m=>m.Kind==MomentKind.FirstBlood).ToArray();
   Require(fbs.Length==9&&fbs.All(f=>match.Rounds.Single(r=>r.Number==f.Round) is var r&&match.Kills.Where(k=>k.TimeMs>=r.StartMs&&k.TimeMs<=r.EndMs).MinBy(k=>k.TimeMs) is { } k&&k.TimeMs==f.StartMs&&k.Killer==f.Player),"Nine first bloods, each the earliest recorded kill of its round");
   var clutches=moments.Where(m=>m.Kind==MomentKind.Clutch).Select(m=>(m.Round,m.Player,m.Badge)).ToArray();
   Require(clutches.SequenceEqual(new[]{(1,P(1306),"1v1"),(4,P(1204),"1v1")})&&moments.Where(m=>m.Kind==MomentKind.Clutch).All(m=>m.EndMs-m.StartMs>=MatchMoments.ClutchMinMs),"Two won clutches (independent alive-count prototype): Reyna #1306 R1 (18.6 s last alive) and Iso R4 (2.4 s), each 1v1");
   var r7=match.Rounds.Single(r=>r.Number==7);var trade=match.Kills.Single(k=>k.TimeMs==852053);
   Require(match.Kills.Single(k=>k.TimeMs==852013) is {Killer:var tk}&&tk==P(1306)&&trade.Killer==P(760)&&trade.Victim==P(1306)&&r7.EndPhaseMs==852070&&r7.EndPhaseMs-852013<MatchMoments.ClutchMinMs&&MatchMoments.ClutchMinMs==1000,
    "R7 is not a clutch: Reyna #760 is last alive at 852013 ms and kills the player who made it 1v1 40 ms later (round end 57 ms after), under the 1 s minimum (an immediate trade)");
   Require(moments.Where(m=>m.Kind is MomentKind.Clutch or MomentKind.UltimateKill).All(m=>m.Derived&&m.Basis.StartsWith("Derived",StringComparison.Ordinal))&&moments.Where(m=>m.Derived).All(m=>m.Kind is MomentKind.Clutch or MomentKind.UltimateKill)
    &&moments.Where(m=>m.Kind==MomentKind.Clutch).All(m=>m.Basis.Contains("round winner inferred"))&&moments.Where(m=>m.Kind==MomentKind.UltimateKill).All(m=>m.Basis.Contains("window chosen")),"Only clutches and ult + kill are labelled derived; their basis names the inferred round winner / the chosen window");
   var ults=moments.Where(m=>m.Kind==MomentKind.UltimateKill).Select(m=>(m.Player,m.Count)).OrderBy(x=>x).ToArray();
   Require(ults.SequenceEqual(new[]{(P(968),1),(P(1204),2)}.OrderBy(x=>x)),"Ult + kill within 15 s: Clove (1 kill) and Iso (2 kills) in round 4");
   var hs=moments.Where(m=>m.Kind==MomentKind.HeadshotStreak).Select(m=>m.Count).Order().ToArray();
   Require(hs.SequenceEqual(new[]{3,3,4})&&moments.Where(m=>m.Kind==MomentKind.HeadshotStreak).All(m=>match.Kills.Where(k=>k.Killer==m.Player&&k.TimeMs>=m.StartMs&&k.TimeMs<=m.EndMs) is var ks&&ks.Count()==m.Count&&ks.All(k=>k.Headshot&&match.RoundAt(k.TimeMs)?.Number==m.Round)),"Headshot streaks (3+ in a row inside one round): Clove 3 in R3, Iso 4 and Reyna #760 3 in R4, every kill flagged headshot");
   Require(moments.Count(m=>m.Kind==MomentKind.SpikePlant)==match.Events.Count(e=>e.Kind==MatchEventKind.SpikePlant)&&moments.Count(m=>m.Kind==MomentKind.SpikePlant)==7&&moments.Count(m=>m.Kind==MomentKind.SpikeDefuse)==1,"Seven recorded spike plants and one defuse");
   var walls=moments.Where(m=>m.Kind==MomentKind.Wallbang).ToArray();var rawWalls=rawKills.Where(k=>k.Wallbang).ToArray();
   Require(walls.Length==1&&rawWalls.Length==1&&walls[0].StartMs==rawWalls[0].Time&&walls[0].Player==rawWalls[0].Killer&&walls[0].Round==rawWalls[0].Round&&walls[0].Badge=="WALL"&&!walls[0].Derived&&walls[0].Title=="Miks · wallbang kill"&&walls[0].Detail.StartsWith("Miks › Reyna #1306 through a wall · Spectre",StringComparison.Ordinal)&&match.Kills.Count(k=>k.Wallbang)==1,
    "One wallbang moment per kill with the recorded wall-penetration flag: 1 of 70, Miks › Reyna #1306 (Spectre) in round 6, recorded, not derived");
   Require(moments.Where(m=>m.Kind is MomentKind.MultiKill or MomentKind.FirstBlood or MomentKind.HeadshotStreak).All(m=>m.Basis.Contains("phase meanings inferred")),"Multi-kill, first blood and headshot streak bases say the round bounds' phase meanings are inferred");
   Require(moments.Count==17+9+2+2+3+1+8&&moments.All(m=>m.JumpMs==Math.Max(0,m.StartMs-2000)&&m.ClipRange(match.DurationMs) is var c&&c.StartMs==Math.Max(0,m.StartMs-2000)&&c.EndMs==Math.Min(match.DurationMs,m.EndMs+2000)),"42 moments (17 multi-kills, 9 first bloods, 2 clutches, 2 ult + kill, 3 headshot streaks, 1 wallbang, 8 spike events); jump = 2 s before, clip = 2 s lead-in to 2 s tail");
   // ---- 2. loop rules
   ReplayWorkArea L(long a,long b)=>new(a,b);
   Require(PlaybackLoop.WithIn(null,null,5000,0,10000)==(5000L,(long?)null)&&PlaybackLoop.WithOut(null,null,5000,0,10000)==((long?)null,5000L),"A lone in or out mark leaves the loop incomplete; the other end is never invented");
   Require(PlaybackLoop.WithIn(2000,6000,3000,0,10000)==(3000L,6000L)&&PlaybackLoop.WithOut(2000,6000,7000,0,10000)==(2000L,7000L),"In before out / out after in move only that mark");
   Require(PlaybackLoop.WithIn(2000,6000,7000,0,10000)==(7000L,(long?)null)&&PlaybackLoop.WithIn(2000,6000,6000,0,10000)==(6000L,(long?)null)&&PlaybackLoop.WithOut(2000,6000,1000,0,10000)==((long?)null,1000L)&&PlaybackLoop.WithOut(2000,6000,2000,0,10000)==((long?)null,2000L)
    &&PlaybackLoop.WithIn(null,null,-50,0,10000)==(0L,(long?)null),"In at or past the out drops the out, out at or before the in drops the in, clamped to the replay");
   Require(!PlaybackLoop.Usable(1000,1099)&&PlaybackLoop.Usable(1000,1100)&&!PlaybackLoop.Usable(1000,null)&&!PlaybackLoop.Usable(null,1000)&&PlaybackLoop.MinMs==100,"The loop runs only with both marks at least 100 ms apart");
   Require(PlaybackLoop.Range(6000,2000,0,10000)==L(2000,6000)&&PlaybackLoop.Range(5000,5050,0,10000)==L(5000,5100)&&PlaybackLoop.Range(9950,9990,0,10000)==L(9900,10000)&&PlaybackLoop.Range(-50,300,0,10000)==L(0,300),"Setting the range swaps crossed marks and keeps at least 100 ms inside the replay");
   Require(PlaybackLoop.Seed(null,null,[1000,2500,4000],7000,0,10000)==L(1000,4000)&&PlaybackLoop.Seed(null,null,[1000],7000,0,10000)==L(7000,10000)&&PlaybackLoop.Seed(null,null,[],2000,0,10000)==L(2000,8000)
    &&PlaybackLoop.Seed(3000,null,[1000,4000],0,0,10000)==L(3000,9000)&&PlaybackLoop.Seed(null,4000,[1000,4000],0,0,10000)==L(0,4000),"Switching on with no usable loop: a lone mark + 6 s, else the active campath's keys (2+), else 6 s from the playhead (shortened at the replay end)");
   Require(PlaybackLoop.Advance(5900,6100,L(2000,6000))==2100&&PlaybackLoop.Advance(5990,6000,L(2000,6000))==2000&&PlaybackLoop.Advance(5000,13000,L(2000,6000))==5000,"Crossing the out point goes back to the in point, keeping the overshoot modulo the length");
   Require(PlaybackLoop.Advance(7000,7100,L(2000,6000))==2000&&PlaybackLoop.Advance(3000,3500,L(2000,6000))==3500&&PlaybackLoop.Advance(1000,1100,L(2000,6000))==1100,"Already past the out point lands on the in point; inside and the lead-in before the in point play on");
   Require(PlaybackLoop.Where(1000,L(2000,6000))=="ahead of the loop"&&PlaybackLoop.Where(2000,L(2000,6000))=="in the loop"&&PlaybackLoop.Where(6000,L(2000,6000))=="after the loop","Loop status names where the playhead is (before / inside / past)");
   var recording=new RecordedPovPlayback(5000,33023);
   var trim=L(17943,33560);
   Require(!recording.ContainsFrame(61369)&&recording.ContainsFrame(33023)&&recording.StartPlaying(61369,trim,null)==17943&&recording.StartPlaying(33023,trim,null)==17943,"An imported POV can play again from its trim after the recorded actor stops moving");
   Require(recording.StartPlaying(21771,trim,null)==21771&&recording.StartPlaying(20,null,null)==5000,"In-range playback resumes at its playhead and an untrimmed recording starts at its first sample");
   Require(recording.IntersectLoop(trim)==L(17943,33023)&&recording.IntersectLoop(L(40000,45000)) is null&&recording.StartPlaying(61369,trim,L(21000,24000))==21000,"Only the part of an active POV loop covered by the actor recording plays");
   // ---- 3. timeline: loop bar and Moments lane (routed pointer events)
   var seq=new SequencerTimeline{PointerForChecks=()=>TimelineVerification.cursor};seq.SetRange(0,match.DurationMs,true);seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),P(1204));seq.SetKeys([],"Campath 1",-1);
   Require(!seq.MomentsVisible,"The Moments timeline lane is hidden by default and can be enabled for highlight editing");seq.MomentsVisible=true;
   seq.SetMoments(TimelineFeed.Moments(moments));TimelineVerification.Lay(seq,1600);TimelineVerification.Pixels(seq,1600);
   var lane=seq.LaneForChecks("Moments")??throw new InvalidOperationException("No Moments lane");var rounds=seq.LaneForChecks("Rounds")!.Value;var kills=seq.LaneForChecks("Kills")!.Value;
   var keysRow=seq.LaneForChecks("Keys")!.Value;Require(keysRow.Top==rounds.Top+rounds.Height&&kills.Top==keysRow.Top+keysRow.Height&&lane.Top==kills.Top+kills.Height&&lane.Height==SequencerTimeline.MomentsHeight,"The keyframe lane sits right under Rounds; the Moments lane follows the selected player's events");
   Require(seq.LaneForChecks("Loop") is {Top:SequencerTimeline.LoopBarTop} loopLane&&loopLane.Top+loopLane.Height<SequencerTimeline.WorkBarTop-3&&SequencerTimeline.WorkBarTop+SequencerTimeline.WorkBarHeight<=SequencerTimeline.RulerHeight&&SequencerTimeline.LoopBarTop>=17,"The loop bar is its own strip on the ruler, above the work-area bar and below the tick labels");
   Require(seq.MomentLabelsDrawn.Count+seq.MomentDotsDrawn==moments.Count&&seq.MomentLabelsDrawn.Count>=15,$"Whole match: every moment is a label or (on collision) a dot ({seq.MomentLabelsDrawn.Count} labels, {seq.MomentDotsDrawn} dots)");
   stats["WholeMatchLane"]=new{Labels=seq.MomentLabelsDrawn.Count,Dots=seq.MomentDotsDrawn};
   var withMoments=seq.DesiredSize.Height;stats["DefaultTimelineHeight"]=withMoments;
   Require(withMoments<=148+SequencerTimeline.MomentsHeight&&seq.LaneForChecks("Keys") is { } keysLane&&keysLane.Top+keysLane.Height<=withMoments,$"The default timeline with the Moments lane fits ruler, rounds, moments, selected-player events and keys into {148+SequencerTimeline.MomentsHeight} px ({withMoments:0} px)");
   // a dot (a label that collided at overview scale) hovers and clicks like a label
   var bounds=moments.Select(m=>(Moment:m,Box:seq.MomentBoundsForChecks(m.Id))).Where(x=>x.Box is not null).Select(x=>(x.Moment,Box:x.Box!.Value)).ToArray();
   var dot=bounds.First(x=>x.Box.Width==8&&x.Box.Height==9&&bounds.Count(o=>o.Box.Contains(new Point(x.Box.Left+x.Box.Width/2,x.Box.Top+x.Box.Height/2)))==1);
   var dotAt=new Point(dot.Box.Left+dot.Box.Width/2,dot.Box.Top+dot.Box.Height/2);TimelineVerification.Move(seq,dotAt);
   Require((seq.HoverText??"").StartsWith(dot.Moment.Title,StringComparison.Ordinal)&&(seq.HoverText??"").Contains("Click to jump 2 s before")&&seq.CursorAtForChecks(dotAt)==Cursors.Hand,$"Hovering a collision dot shows its moment ({dot.Moment.Title}) and the hand cursor");
   TimelineMoment? dotClicked=null;var dotScrubs=new List<long>();void OnDot(TimelineMoment m)=>dotClicked=m;void OnDotScrub(long t)=>dotScrubs.Add(t);seq.MomentClicked+=OnDot;seq.Scrub+=OnDotScrub;TimelineVerification.Click(seq,dotAt);seq.MomentClicked-=OnDot;seq.Scrub-=OnDotScrub;
   Require(dotClicked?.Id==dot.Moment.Id&&dotScrubs.Count==0,"Clicking a collision dot raises MomentClicked for that moment (no scrub)");
   seq.Fit(iso4k.StartMs-3000,iso4k.EndMs+3000);TimelineVerification.Lay(seq,1600);TimelineVerification.Pixels(seq,1600);var box=seq.MomentBoundsForChecks(iso4k.Id)??throw new InvalidOperationException("4K label not drawn");
   var at=new Point(box.Left+box.Width/2,box.Top+box.Height/2);TimelineVerification.Move(seq,at);Require((seq.HoverText??"").Contains("Iso · 4K")&&(seq.HoverText??"").Contains("Click to jump 2 s before"),"Hovering the 4K label shows its title, detail and click hint");
   TimelineMoment? clicked=null;var scrubs=new List<long>();seq.MomentClicked+=m=>clicked=m;seq.Scrub+=scrubs.Add;TimelineVerification.Click(seq,at);
   Require(clicked?.Id==iso4k.Id&&scrubs.Count==0,"Clicking a moment label raises MomentClicked (no scrub)");
   TimelineMoment? context=null;seq.MomentContext+=m=>context=m;TimelineVerification.Click(seq,at,MouseButton.Right);Require(context?.Id==iso4k.Id,"Right-clicking a moment label asks for its context menu");
   Require(seq.CursorAtForChecks(at)==Cursors.Hand,"Moment labels show the hand cursor");
   // loop bar
   var loopEvents=new List<CineLoop?>();var arms=0;seq.LoopChanged+=loopEvents.Add;seq.LoopArmed+=()=>arms++;seq.SetWorkArea(new ReplayWorkArea(520000,540000));var workBefore=seq.WorkArea;
   seq.Fit(515000,545000);seq.Playhead=1;TimelineVerification.Lay(seq,1600);
   seq.SetLoopIn(525000);TimelineVerification.Pixels(seq,1600);
   Require(seq.Loop is null&&seq.LoopIn==525000&&seq.LoopOut is null&&seq.LoopHeaderForChecks=="set out"&&loopEvents.Count==1&&loopEvents[0] is {StartMs:525000,EndMs:null,Enabled:false},"Loop in alone: incomplete (header \"set out\"), nothing to run");
   seq.SetLoopOut(530000);TimelineVerification.Pixels(seq,1600);
   Require(seq.Loop==L(525000,530000)&&!seq.LoopEnabled&&loopEvents.Count==2&&seq.WorkArea==workBefore&&seq.LoopHeaderForChecks=="off · 5 s"&&arms==0,"Loop in then out: a 5 s loop, off until toggled, the work area untouched, the playhead not moved");
   var ly=SequencerTimeline.LoopBarYForChecks;Require(seq.CursorAtForChecks(new Point(seq.XForChecks(525000),ly))==Cursors.SizeWE&&seq.CursorAtForChecks(new Point(seq.XForChecks(527500),ly))==Cursors.SizeAll,"Loop handles show the resize cursor, the bar the move cursor");
   seq.DragLoopForChecks(seq.XForChecks(527500),seq.XForChecks(532500));Require(seq.Loop==L(530000,535000)&&seq.WorkArea==workBefore,"Dragging the loop bar slides both ends (5 s kept) and leaves the work area alone");
   seq.DragLoopForChecks(seq.XForChecks(535000),seq.XForChecks(537000));Require(seq.Loop==L(530000,537000),"Dragging the out handle trims the loop");
   seq.DragLoopForChecks(seq.XForChecks(530000),seq.XForChecks(539000));Require(seq.Loop==L(537000,539000),"Dragging the in handle past the out swaps their roles");
   seq.SetLoopRange(L(530000,537000));
   seq.DragWorkAreaForChecks(seq.XForChecks(530000),seq.XForChecks(531000));Require(seq.WorkArea==new ReplayWorkArea(521000,541000)&&seq.Loop==L(530000,537000),"Sliding the work area leaves the loop alone (separate bars)");
   TimelineVerification.Click(seq,new Point(40,ly));Require(seq.LoopEnabled&&seq.ActiveLoop==L(530000,537000)&&loopEvents[^1] is {StartMs:530000,EndMs:537000,Enabled:true}&&arms==1&&seq.LoopHeaderForChecks=="on · 7 s","Clicking the ruler header's Loop row switches the loop on and asks to bring the playhead into it");
   scrubs.Clear();TimelineVerification.Click(seq,new Point(seq.XForChecks(526000),10));Require(scrubs.SequenceEqual([526000L])&&seq.Loop==L(530000,537000),"Clicking the ruler above the bars still scrubs");
   seq.Playhead=526000;TimelineVerification.Move(seq,new Point(seq.XForChecks(533000),ly));
   Require((seq.HoverText??"").StartsWith("Playback loop · on",StringComparison.Ordinal)&&(seq.HoverText??"").Contains("playhead ahead of the loop")&&(seq.HoverText??"").Contains("renders use the work area"),"Hovering the loop bar explains it: range, where the playhead is, playback only");
   ContextMenu? menu=null;seq.MenuForChecks=m=>menu=m;seq.OpenLoopMenuForChecks(533000);
   Require(menu is not null&&new[]{"Loop playback","Set loop in here (8:53.000)","Loop in at playhead","Loop out at playhead","Loop to work area","Work area to loop","Fit loop","Clear loop"}.All(h=>menu.Items.OfType<MenuItem>().Any(i=>(i.Header as string)==h)),"The loop menu lists toggle, in / out here and at the playhead, loop to work area, work area to loop, fit and clear");
   menu=null;var view0=(seq.ViewStart,seq.ViewEnd);var enabled0=seq.LoopEnabled;TimelineVerification.Click(seq,new Point(40,ly),MouseButton.Right);
   Require(menu is not null&&Item(menu,"Loop playback") is not null&&!menu.Items.OfType<MenuItem>().Any(i=>(i.Header as string ?? "").Contains("here",StringComparison.Ordinal))&&(seq.ViewStart,seq.ViewEnd)==view0&&seq.LoopEnabled==enabled0,"Right-clicking the ruler header's Loop row opens the Loop menu without \"here\" entries (the header has no time), without panning or toggling");
   var loopHeaderMenu=menu;menu=null;TimelineVerification.Click(seq,new Point(40,SequencerTimeline.WorkBarTop+SequencerTimeline.WorkBarHeight/2),MouseButton.Right);
   Require(menu is not null&&menu!=loopHeaderMenu&&menu.Items.OfType<MenuItem>().Any(i=>(i.Header as string ?? "").StartsWith("Set start at playhead",StringComparison.Ordinal))&&!menu.Items.OfType<MenuItem>().Any(i=>(i.Header as string ?? "").Contains("here",StringComparison.Ordinal))&&(seq.ViewStart,seq.ViewEnd)==view0,"Right-clicking the header's Work area row opens the work-area menu without \"here\" entries, without panning");
   menu=null;seq.OpenLoopMenuForChecks(533000);
   Click(Item(menu!,"Work area to loop"));Require(seq.WorkArea==L(530000,537000),"Work area to loop: the render work area takes the loop's range");
   seq.ToggleLoop();seq.SetWorkArea(new ReplayWorkArea(500000,510000),true);menu=null;seq.OpenWorkAreaMenuForChecks(505000);Click(Item(menu!,"Loop to work area"));
   Require(seq.Loop==L(500000,510000)&&!seq.LoopEnabled,"Loop to work area: the loop takes the work area's range and keeps on / off");
   menu=null;seq.OpenLoopMenuForChecks(505000);Click(Item(menu!,"Clear loop"));Require(seq.LoopState is null&&!seq.LoopEnabled&&loopEvents[^1] is null&&seq.LoopHeaderForChecks=="none","Clear loop removes both marks and switches it off");
   menu=null;seq.OpenLoopMenuForChecks(505000);Require(!Item(menu!,"Work area to loop").IsEnabled&&!Item(menu!,"Clear loop").IsEnabled,"With no loop, Work area to loop and Clear loop are disabled");
   seq.Playhead=505000;seq.ToggleLoop();Require(seq.ActiveLoop==L(505000,511000),"Switching on with no loop and no campath keys: 6 s from the playhead");
   seq.ClearLoop();seq.SetKeys([new CameraKey{Id="a",TimeMs=502000},new CameraKey{Id="b",TimeMs=508500}],"Campath 1",-1);seq.ToggleLoop();Require(seq.ActiveLoop==L(502000,508500),"Switching on with no loop uses the active campath's first..last key");
   seq.ClearLoop();seq.SetLoopIn(520000);seq.ToggleLoop();Require(seq.ActiveLoop==L(520000,526000),"A lone in mark switched on closes 6 s after it");
   seq.SetLoopIn(526000);Require(seq.LoopEnabled&&seq.ActiveLoop is null&&seq.LoopIn==526000&&seq.LoopOut is null&&seq.LoopHeaderForChecks=="on · set out","In past the out while on: armed but waiting for a new out (not running)");
   seq.SetKeys([],"Campath 1",-1);
   seq.Fit(100000,130000);var span=seq.ViewEnd-seq.ViewStart;seq.Reveal(200000,200000);var afterRight=(seq.ViewStart,seq.ViewEnd);seq.Reveal(195000,199000);var onScreen=(seq.ViewStart,seq.ViewEnd);seq.Reveal(150000,150000);
   Require(Math.Abs(afterRight.ViewEnd-(200000+span*.03))<1e-6&&Math.Abs(afterRight.ViewEnd-afterRight.ViewStart-span)<1e-6&&onScreen==afterRight&&Math.Abs(seq.ViewStart-(150000-span*.03))<1e-6&&Math.Abs(seq.ViewEnd-seq.ViewStart-span)<1e-6,
    "Jumping to an off-screen event pans it 3 % inside the view without zooming; on-screen targets do not move the view");
   seq.MenuForChecks=null;seq.SetLoopState(new CineLoop{StartMs=531000,Enabled=false});seq.SetWorkArea(new ReplayWorkArea(522000,541000));seq.Fit(512000,548000);seq.Playhead=533000;
   var png=Path.Combine(root,"timeline-loop-incomplete.png");TimelineVerification.Png(seq,1600,png);images.Add(png);
   seq.SetLoopState(new CineLoop{StartMs=531000,EndMs=536000,Enabled=false});seq.SetWorkArea(new ReplayWorkArea(522000,541000));seq.Fit(512000,548000);seq.Playhead=533000;
   png=Path.Combine(root,"timeline-loop-off.png");TimelineVerification.Png(seq,1600,png);images.Add(png);
   seq.SetLoopState(new CineLoop{StartMs=531000,EndMs=536000,Enabled=true});seq.SetWorkArea(new ReplayWorkArea(522000,541000));seq.SelectedMoment=iso4k.Id;seq.Fit(512000,548000);seq.Playhead=533000;
   png=Path.Combine(root,"timeline-loop-moments.png");TimelineVerification.Png(seq,1600,png);images.Add(png);
   seq.Fit(0,match.DurationMs);png=Path.Combine(root,"timeline-moments-match.png");TimelineVerification.Png(seq,1600,png);images.Add(png);
   // ---- 4. project round trip
   var plain=CineProject.CreateNew("Loop check",ReplayClip.ExpectedReplaySha256,"replay.vrf",new DateTimeOffset(2026,10,19,12,0,0,TimeSpan.Zero));var plainBytes=CineProjectStore.Serialize(plain);
   using(var doc=JsonDocument.Parse(plainBytes))Require(!doc.RootElement.TryGetProperty("Loop",out _),"A project without a loop writes no Loop member (older projects keep their exact bytes)");
   Require(CineProjectStore.Parse(plainBytes,match.DurationMs).Loop is null&&CineProjectStore.Serialize(CineProjectStore.Parse(plainBytes,match.DurationMs)).SequenceEqual(plainBytes),"A project without Loop reads as no loop and re-serializes byte for byte");
   plain.Loop=new CineLoop{StartMs=462000,EndMs=465500,Enabled=true};var looped=CineProjectStore.Parse(CineProjectStore.Serialize(plain),match.DurationMs);
   Require(looped.Loop is {StartMs:462000,EndMs:465500,Enabled:true},"Loop round-trips through the project file");
   plain.Loop=new CineLoop{StartMs=462000,Enabled=false};var lone=CineProjectStore.Serialize(plain);
   using(var doc=JsonDocument.Parse(lone))Require(doc.RootElement.GetProperty("Loop") is var lm&&lm.TryGetProperty("StartMs",out _)&&!lm.TryGetProperty("EndMs",out _)&&CineProjectStore.Parse(lone,match.DurationMs).Loop is {StartMs:462000,EndMs:null,Enabled:false},"A lone in mark round-trips (no EndMs member)");
   bool Refused(CineLoop l){plain.Loop=l;try{CineProjectStore.Parse(CineProjectStore.Serialize(plain),match.DurationMs);return false;}catch(InvalidDataException){return true;}}
   Require(Refused(new(){StartMs=5000,EndMs=5000})&&Refused(new(){StartMs=-1,EndMs=5000})&&Refused(new(){StartMs=0,EndMs=match.DurationMs+1})&&Refused(new(){Enabled=true})&&Refused(new(){EndMs=-5}),"Empty, crossed, negative, out-of-replay or mark-less loops are refused");plain.Loop=null;
   // ---- 5. the real studio (GPU, off-screen)
   MomentsPanel.ResetFilterForChecks();
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
   RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Loop and moments check",ReplayViewerLauncher.BundledReplay);var projectFile=session.PathName;
   var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);window=w;
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
   void Press(Key key){var source=PresentationSource.FromVisual(w)!;w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});}
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var momentsSection=Find<Expander>(w).Single(e=>e.Name=="MomentsSection");
   Require(!momentsSection.IsExpanded&&!w.Timeline.MomentsVisible&&w.Timeline.LaneForChecks("Moments") is null,"The Studio starts with the Moments section collapsed and its optional timeline lane hidden");
   momentsSection.IsExpanded=true;w.Timeline.MomentsVisible=true;w.UpdateLayout();
   var named=Find<FrameworkElement>(w).ToArray();var panel=w.MomentsOutliner;
   Require(named.Any(e=>e.Name=="Outliner")&&named.Any(e=>e.Name=="CampathList")&&named.Any(e=>e.Name=="MomentsPanel")&&named.Any(e=>e.Name=="MomentsList")&&named.OfType<Button>().Any(b=>b.Name=="LoopToggle")&&named.OfType<Button>().Any(b=>b.Name=="TimelineOptions"),"The Outliner has Campaths, Keys and Moments; the transport has the loop toggle and the timeline options");
   Require(panel.RowCount==moments.Count&&w.Timeline.MomentsForChecks.Count==moments.Count&&w.Moments.Count==moments.Count,$"All {moments.Count} moments are listed in the Outliner and on the timeline");
   Require(w.Project.Loop is null&&!w.Timeline.LoopEnabled,"A new project has no loop");
   var timelineScroller=Find<ScrollViewer>(w).First(x=>x.Name=="TimelineScroller");
   void TimelineFits(string size){w.UpdateLayout();var keysLane=w.Timeline.LaneForChecks("Keys");var momentsLane=w.Timeline.LaneForChecks("Moments");var bottom=keysLane is { } kl?kl.Top+kl.Height:double.NaN;stats["TimelineAt"+size]=new{KeysBottom=bottom,Viewport=timelineScroller.ViewportHeight,Offset=timelineScroller.VerticalOffset};
    Require(momentsLane is not null&&keysLane is not null&&bottom<=timelineScroller.ViewportHeight+.5&&timelineScroller.VerticalOffset==0,$"At {size} the studio's optional Moments lane and the whole Keys lane fit without scrolling (keys end at {bottom:0} of {timelineScroller.ViewportHeight:0} px)");}
   TimelineFits("1600x930");
   // keybinds: resolution of the modified defaults, then the real routed path for L
   Require(Keybinds.Fired(Key.OemOpenBrackets,ModifierKeys.Shift).SequenceEqual([KeyAction.SetLoopIn])&&Keybinds.Fired(Key.OemCloseBrackets,ModifierKeys.Shift).SequenceEqual([KeyAction.SetLoopOut])&&Keybinds.Fired(Key.OemOpenBrackets,ModifierKeys.None).SequenceEqual([KeyAction.SetWorkAreaStart])
    &&Keybinds.Fired(Key.L,ModifierKeys.None).SequenceEqual([KeyAction.ToggleLoop])&&Keybinds.Fired(Key.PageDown,ModifierKeys.Shift).SequenceEqual([KeyAction.NextKill])&&Keybinds.Fired(Key.PageUp,ModifierKeys.Shift).SequenceEqual([KeyAction.PreviousKill])
    &&Keybinds.Fired(Key.PageDown,ModifierKeys.Control).SequenceEqual([KeyAction.NextEvent])&&Keybinds.Fired(Key.PageUp,ModifierKeys.Control).SequenceEqual([KeyAction.PreviousEvent])&&Keybinds.Fired(Key.PageDown,ModifierKeys.None).SequenceEqual([KeyAction.NextKey]),
    "Default keys: Shift+[ / Shift+] loop in / out (beside the work area's [ / ]), L loop, Shift+Page Up / Down kills, Ctrl+Page Up / Down events (Page Up / Down stay on keys)");
   w.SelectTab(1);w.SelectPlayer(P(1204));w.SeekTo(462000);w.Dispatch(KeyAction.SetLoopIn);var workBeforeLoop=w.Project.WorkArea;
   Require(w.Project.Loop is {StartMs:462000,EndMs:null,Enabled:false}&&w.StatusText.StartsWith("Loop in at 7:42.000",StringComparison.Ordinal)&&w.Dirty,"Loop in alone: the project keeps a lone in mark and the status asks for the out point");
   w.SeekTo(463500);w.Dispatch(KeyAction.SetLoopOut);
   Require(w.Project.Loop is {StartMs:462000,EndMs:463500,Enabled:false}&&w.Project.WorkArea==workBeforeLoop&&w.TimeMs==463500,"Loop in / out at the playhead set the project's loop (off), leave the work area and do not move the playhead");
   stats["FocusBeforeL"]=Keyboard.FocusedElement?.GetType().Name??"none";stats["ModifiersBeforeL"]=Keyboard.Modifiers.ToString();Keyboard.ClearFocus();Press(Key.L);
   Require(w.Timeline.ActiveLoop==L(462000,463500)&&w.Project.Loop is {Enabled:true}&&w.TimeMs==462000,"L (routed key event, no editing control focused) switches looping on and brings the playhead (at the out point) to the in point");
   Require(w.SequenceRange(true)==(workBeforeLoop!.StartMs,workBeforeLoop.EndMs)&&w.SequenceRange(false)==(workBeforeLoop.StartMs,workBeforeLoop.EndMs),"Renders still take the work area, not the loop");
   // real playback wraps at the out point
   w.SeekTo(463000);var wrapsBefore=w.LoopWraps;var seen=new List<long>();w.TogglePlay();var watch=System.Diagnostics.Stopwatch.StartNew();
   while(watch.ElapsedMilliseconds<30000&&(w.LoopWraps<wrapsBefore+2||!seen.Any(t=>t<462600)||!seen.Any(t=>t>463100))){seen.Add(w.TimeMs);await Task.Delay(25);}seen.Add(w.TimeMs);
   Require(w.LoopWraps>=wrapsBefore+2&&seen.All(t=>t>=462000&&t<463500)&&seen.Any(t=>t<462600)&&seen.Any(t=>t>463100),$"Real playback goes back from the out point to the in point and stays inside the loop ({w.LoopWraps-wrapsBefore} wraps, {seen.Count} samples, {seen.Min()}–{seen.Max()} ms)");
   stats["Playback"]=new{Wraps=w.LoopWraps-wrapsBefore,Samples=seen.Count,Min=seen.Min(),Max=seen.Max(),Ms=watch.ElapsedMilliseconds};
   w.SeekTo(470000);watch.Restart();while(watch.ElapsedMilliseconds<1500&&!(w.TimeMs>=462000&&w.TimeMs<463500))await Task.Delay(10);var landed=w.TimeMs;
   Require(landed>=462000&&landed<463500&&w.IsPlaying,$"Seeking past the out point while playing goes back to the in point, landed at {landed} ms");
   w.StopPlayback();w.SeekTo(470000);await Task.Delay(250);Require(w.TimeMs==470000&&!w.IsPlaying,"A paused playhead past the out point is left alone");
   w.TogglePlay();var started=w.TimeMs;await Task.Delay(200);var after=w.TimeMs;w.StopPlayback();Require(started==462000&&after>=462000&&after<463500,"Play from past the loop starts at its in point");
   w.SeekTo(461400);var lead=new List<long>();w.TogglePlay();wrapsBefore=w.LoopWraps;watch.Restart();while(watch.ElapsedMilliseconds<4000&&w.LoopWraps<wrapsBefore+1){lead.Add(w.TimeMs);await Task.Delay(25);}lead.Add(w.TimeMs);w.StopPlayback();
   Require(lead.Any(t=>t>=461400&&t<462000)&&w.LoopWraps>=wrapsBefore+1&&lead.All(t=>t>=461400&&t<463500),$"Play from before the in point plays the lead-in into the loop, then loops ({lead.Count(t=>t<462000)} lead-in samples)");
   // a scrub drag past the out point while playing is not fought; on release playback goes back to the in point
   w.Timeline.Fit(455000,475000);w.UpdateLayout();var scrubAt=new Point(w.Timeline.XForChecks(470000),10);w.SeekTo(462500);w.TogglePlay();wrapsBefore=w.LoopWraps;w.Timeline.PointerForChecks=()=>TimelineVerification.cursor;
   long held,released;bool scrubbing;
   try{TimelineVerification.Down(w.Timeline,MouseButton.Left,scrubAt);await Task.Delay(400);held=w.TimeMs;scrubbing=w.Timeline.IsScrubbing;TimelineVerification.Up(w.Timeline,MouseButton.Left,scrubAt);}finally{w.Timeline.PointerForChecks=null;}
   var heldWraps=w.LoopWraps-wrapsBefore;watch.Restart();while(watch.ElapsedMilliseconds<1500&&w.TimeMs>=463500)await Task.Delay(10);released=w.TimeMs;w.StopPlayback();
   Require(scrubbing&&held>=470000&&heldWraps==0&&released>=462000&&released<463500,$"A scrub drag past the out point while playing is not fought (held at {held} ms, no wrap); after release playback goes back to the in point ({released} ms)");
   // Play cinematic keeps its own range: a campath running past the out point is not looped
   w.SelectTab(0);w.SeekTo(462200);w.AddKey();w.SeekTo(464300);w.AddKey();var cinematicKeys=w.Editor.Active.Keys.Count;wrapsBefore=w.LoopWraps;var cine=new List<long>();w.PlayCinematic();watch.Restart();
   while(watch.ElapsedMilliseconds<5000&&w.IsPlaying){cine.Add(w.TimeMs);await Task.Delay(25);}cine.Add(w.TimeMs);var cineStopped=!w.IsPlaying;w.Dispatch(KeyAction.Stop);w.SelectTab(1);
   Require(cinematicKeys==2&&cineStopped&&w.LoopWraps==wrapsBefore&&cine.Max()==464300&&cine.Any(t=>t>463600)&&w.Timeline.ActiveLoop==L(462000,463500),$"Play cinematic runs its campath (462.2–464.3 s) past the loop's out point without wrapping and stops at the last key ({cine.Count} samples, max {cine.Max()} ms)");
   Keyboard.ClearFocus();Press(Key.L);Require(!w.Timeline.LoopEnabled&&w.Project.Loop is {StartMs:462000,EndMs:463500,Enabled:false},"L again turns looping off and keeps the marks");
   w.SeekTo(463200);w.TogglePlay();watch.Restart();while(watch.ElapsedMilliseconds<3000&&w.TimeMs<463700)await Task.Delay(25);var passed1=w.TimeMs;w.StopPlayback();Require(passed1>=463700,"With looping off playback runs past the out point");
   // menus: Timeline (via the timeline's own commands) and Work area <-> loop
   w.Timeline.WorkAreaToLoop();Require(w.Project.WorkArea==L(462000,463500),"Work area to loop updates the project's work area");
   w.Timeline.SetWorkArea(new ReplayWorkArea(461000,466000),true);w.Timeline.LoopToWorkArea();Require(w.Project.Loop is {StartMs:461000,EndMs:466000,Enabled:false},"Loop to work area moves the project's loop and keeps it off");
   // next / previous kill (selected player) and match event
   var isoKills=MatchMoments.KillTimes(match,P(1204));w.SeekTo(0);w.Dispatch(KeyAction.NextKill);var k1=w.TimeMs;w.Dispatch(KeyAction.NextKill);var k2=w.TimeMs;w.Dispatch(KeyAction.PreviousKill);var k3=w.TimeMs;
   Require(isoKills.Length==7&&k1==isoKills[0]-2000&&k2==isoKills[1]-2000&&k3==k1&&w.StatusText.StartsWith("Kill 1 of 7",StringComparison.Ordinal),"Next / previous kill step through Iso's 7 kills, 2 s before each");
   w.SeekTo(isoKills[^1]);w.Dispatch(KeyAction.NextKill);Require(w.TimeMs==isoKills[^1]&&w.StatusText.Contains("No later kill"),"Next kill after the last one stays put and says so");
   var events=MatchMoments.EventTimes(match);w.SeekTo(0);w.Dispatch(KeyAction.NextEvent);var e1=w.TimeMs;w.Dispatch(KeyAction.NextEvent);var e2=w.TimeMs;w.SeekTo(600000);w.Dispatch(KeyAction.PreviousEvent);var e3=w.TimeMs;
   var expectedPrev=events.Last(t=>t-2000<600000);
   Require(events.Length==match.Kills.Select(k=>k.TimeMs).Distinct().Count()+match.TimelineEvents.Count(e=>e.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse or MatchEventKind.Ultimate&&!match.Kills.Any(k=>k.TimeMs==e.TimeMs))&&e1==events[0]-2000&&e2==events[1]-2000&&e3==expectedPrev-2000,"Next / previous event step through every kill, plant, defuse and ultimate marker, 2 s before each");
   stats["Navigation"]=new{IsoKills=isoKills,Events=events.Length,FirstEvent=events[0],PreviousBefore600000=expectedPrev};
   // Outliner Moments: double-click, context actions, timeline click, filter
   var row=panel.RowForChecks(iso4k.Id)??throw new InvalidOperationException("4K row missing");w.SelectPlayer(P(760));w.SelectTab(1);
   TimelineVerification.Down(row,MouseButton.Left,new Point(5,5),2);
   Require(w.SelectedPlayer==P(1204)&&w.TimeMs==iso4k.JumpMs&&panel.SelectedId==iso4k.Id&&w.Timeline.SelectedMoment==iso4k.Id,"Double-clicking the 4K row selects Iso and puts the playhead 2 s before the first kill");
   ContextMenu? cm=null;w.ContextMenuForChecks=m=>cm=m;TimelineVerification.Up(row,MouseButton.Right,new Point(5,5));
   Require(cm is not null&&new[]{"Go to moment (2 s before)","Set work area","Set loop","New campath here"}.All(h=>cm.Items.OfType<MenuItem>().Any(i=>(i.Header as string)==h)),"Right-clicking a moment row offers Go to, Set work area, Set loop and New campath here");
   var clip=iso4k.ClipRange(match.DurationMs);Click(Item(cm!,"Set work area"));Require(w.Project.WorkArea==clip&&w.Timeline.WorkArea==clip,"Set work area uses the moment with a 2 s lead-in and tail");
   w.SeekTo(100000);Click(Item(cm!,"Set loop"));Require(w.Project.Loop is { } pl&&pl.StartMs==clip.StartMs&&pl.EndMs==clip.EndMs&&pl.Enabled&&w.TimeMs==clip.StartMs,"Set loop loops the moment (on) and brings the playhead to its in point");
   var shotsBefore=w.Editor.Shots.Count;Click(Item(cm!,"New campath here"));
   Require(w.Editor.Shots.Count==shotsBefore+1&&w.Editor.Active.Name=="Iso 4K R4"&&w.Editor.Active.Keys.Count==0&&w.Tab==0&&w.TimeMs==iso4k.JumpMs&&w.SelectedPlayer==P(1204),"New campath here adds an empty campath named after the moment, in the Shot camera at the lead-in");
   var pov=match.PovCameraOrLastValid(P(1204),w.TimeMs,w.PlayerCameraFov).Pose;Require(Math.Abs(w.FreePose.X-pov.X)<25&&Math.Abs(w.FreePose.Y-pov.Y)<25&&Math.Abs(w.FreePose.Z-pov.Z)<25,"The new campath's free camera starts from Iso's recorded view (within 25 cm: presentation camera motion applies)");
   var clutch=moments.First(m=>m.Kind==MomentKind.Clutch);w.Timeline.Fit(clutch.StartMs-5000,clutch.EndMs+5000);w.UpdateLayout();await Settle();
   var cb=w.Timeline.MomentBoundsForChecks(clutch.Id)??throw new InvalidOperationException("Clutch label not drawn in the studio timeline");var cp=new Point(cb.Left+cb.Width/2,cb.Top+cb.Height/2);w.Timeline.PointerForChecks=()=>cp;
   try{TimelineVerification.Click(w.Timeline,cp);}finally{w.Timeline.PointerForChecks=null;}
   Require(w.TimeMs==clutch.JumpMs&&w.SelectedPlayer==clutch.Player&&panel.SelectedId==clutch.Id,"Clicking a clutch label on the studio timeline jumps 2 s before it and selects it in the Outliner");
   panel.SetFilterForChecks(Enum.GetValues<MomentKind>().Where(k=>k!=MomentKind.Clutch),false);Require(panel.RowCount==2&&w.Timeline.MomentsForChecks.Count==2,"Filtering to clutches lists the 2 clutches in the Outliner and on the timeline");
   panel.SetFilterForChecks([],true);var mine=moments.Count(m=>m.Player==w.SelectedPlayer);Require(panel.RowCount==mine&&w.Timeline.MomentsForChecks.Count==mine,"Only the selected player filters both views");
   ContextMenu? fm=null;panel.MenuForChecks=m=>fm=m;panel.OpenFilterForChecks();Click(Item(fm!,"Show all moments"));Require(panel.RowCount==moments.Count,"Show all moments resets the filter");
   // screenshots of the studio with a looped moment
   w.ContextMenuForChecks=null;w.SelectTab(0);w.SelectPlayer(P(1204));w.SetLoopToMoment(iso4k);w.GoToMoment(iso4k);w.Timeline.Fit(iso4k.StartMs-12000,iso4k.EndMs+12000);w.Refresh();await Settle();
   var scroller=Find<ScrollViewer>(w).First(x=>x.Name=="MomentsScroller");var r4k=panel.RowForChecks(iso4k.Id)!;var rowTop=r4k.TransformToAncestor(scroller).Transform(new Point(0,0)).Y;
   Require(scroller.VerticalOffset>0&&rowTop>=0&&rowTop+r4k.ActualHeight<=scroller.ViewportHeight+0.5,$"Going to a moment scrolls its Outliner row into view (offset {scroller.VerticalOffset:0}, row at {rowTop:0} of {scroller.ViewportHeight:0} px)");
   png=Path.Combine(root,"studio-loop-moments.png");await DollyVerification.CaptureAsync(w,png);images.Add(png);
   w.Timeline.Fit(0,match.DurationMs);w.SeekTo(clutch.JumpMs);w.Refresh();await Settle();png=Path.Combine(root,"studio-moments-match.png");await DollyVerification.CaptureAsync(w,png);images.Add(png);
   // save and reopen
   w.Timeline.ClearLoop();w.SeekTo(500000);w.Dispatch(KeyAction.SetLoopIn);Require(w.SaveProject()&&CineProjectStore.Read(projectFile,match.DurationMs).Loop is {StartMs:500000,EndMs:null,Enabled:false},"A lone in mark is saved as such");
   w.SetLoopToMoment(iso4k);
   Require(w.SaveProject(),"The project saves");var saved=CineProjectStore.Read(projectFile,match.DurationMs);
   Require(saved.Loop is { } sl&&sl.StartMs==clip.StartMs&&sl.EndMs==clip.EndMs&&sl.Enabled&&saved.WorkArea==w.Project.WorkArea&&saved.Shots.Any(s=>s.Name=="Iso 4K R4"),"Save then read: the loop (on), work area and moment campath are in the project file");
   w.Timeline.ClearLoop();Require(w.SaveProject()&&CineProjectStore.Read(projectFile,match.DurationMs).Loop is null&&!File.ReadAllText(projectFile).Contains("\"Loop\"",StringComparison.Ordinal),"Clearing the loop and saving removes the Loop member again");
   w.Width=1904;w.Height=1041;w.UpdateLayout();await Settle();TimelineFits("1904x1041");
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"loop-moments-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(LoopMomentsVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Scope="Moments are computed from the pinned whole-match data; clutches and ult + kill are derived (clutch round winners inferred, the 1 s clutch minimum and the ult window chosen). Off-screen studio with the real GPU renderer and routed key / mouse events; physical input on the user's monitor is not exercised."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
}
