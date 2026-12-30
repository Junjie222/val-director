using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-timeline <new-dir> [players-kills-folder]: renders SequencerTimeline + PlayersList headless at 1600 px (and 1100 px) with the
// real research marker data (timeline_markers.json, kills.csv, rounds.csv, alive_intervals.csv; read only here, the app feeds MatchData).
// The four files ship beside the exe in timeline-fixture\ (csproj Content link to research\players-kills) and are SHA-256 pinned.
// It also drives both controls with synthesized WPF routed mouse events. No window is shown and the real mouse is never captured: the
// controls have no PresentationSource, and pointer positions are injected through PointerForChecks (the one seam over e.GetPosition).
static class TimelineVerification
{
 public static string DefaultData=>Path.Combine(AppContext.BaseDirectory,"timeline-fixture");
 static readonly (string File,string Sha256)[] Pinned=[("timeline_markers.json","0e6e18704f0b3bbb88689b93f4b9b322a140d3966675e3269296e1ae793300f0"),("kills.csv","a44b677f03b33226d1b1ff9b8825fdeb20565db84b2487bb5db840c950157829"),
  ("rounds.csv","40b96938a9d37b15f5e04433eb81ede81cd4d5f001f41fd64a63050ea2397bbc"),("alive_intervals.csv","67d4639b813dcd3c4f40d11db73baa8ac1de06ddfcc26ddec5fb04bf5dd4755e")];
 // throws when a fixture file is missing or differs from its pinned hash (the checks assert exact counts of this one replay's data)
 internal static void RequirePinned(string folder){foreach(var (file,sha) in Pinned){var path=Path.Combine(folder,file);if(!File.Exists(path))throw new FileNotFoundException("Timeline fixture is missing: "+path);if(Sha(path)!=sha)throw new InvalidDataException("Timeline fixture changed: "+path+" no longer matches its pinned SHA-256.");}}
 internal static Point cursor;
 sealed record Fixture(List<TimelinePlayer> Players,List<int> Guids,List<TimelineRound> Rounds,List<TimelineMarker> Markers,List<TimelineBand> Coverage,int Recording,Dictionary<string,object> Facts);
 static List<string> Split(string line)
 {
  var cells=new List<string>();var sb=new StringBuilder();var quoted=false;
  for(var i=0;i<line.Length;i++){var c=line[i];if(quoted){if(c=='"'){if(i+1<line.Length&&line[i+1]=='"'){sb.Append('"');i++;}else quoted=false;}else sb.Append(c);}else if(c=='"')quoted=true;else if(c==','){cells.Add(sb.ToString());sb.Clear();}else sb.Append(c);}
  cells.Add(sb.ToString());return cells;
 }
 internal static List<Dictionary<string,string>> Csv(string path){var lines=File.ReadAllLines(path);var head=Split(lines[0]);return [..lines.Skip(1).Where(l=>l.Length>0).Select(l=>{var c=Split(l);return head.Select((h,i)=>(h,v:i<c.Count?c[i]:"")).ToDictionary(x=>x.h,x=>x.v);})];}
 internal static string Sha(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
 static Fixture Load(string folder)
 {
  RequirePinned(folder);var markersPath=Path.Combine(folder,"timeline_markers.json");using var doc=JsonDocument.Parse(File.ReadAllText(markersPath));var rootEl=doc.RootElement;
  var guids=new List<int>();var players=new List<TimelinePlayer>();var recording=-1;var rawPlayers=rootEl.GetProperty("players").EnumerateArray().ToList();
  var alive=Csv(Path.Combine(folder,"alive_intervals.csv"));
  foreach(var p in rawPlayers)
  {
   var guid=p.GetProperty("character_guid").GetInt32();var display=p.GetProperty("agent_display_inferred").GetString()??"";var codename=p.GetProperty("agent_codename").GetString()??"?";var known=!display.StartsWith('(');var agent=known?display:codename;
   var team=(p.GetProperty("team_inferred").GetString()??"?")[0];var rec=p.GetProperty("recording_player").GetBoolean();if(rec)recording=players.Count;
   var spans=alive.Where(a=>a["character"]==guid.ToString(TimelineInk.Inv)).Select(a=>(long.Parse(a["alive_from_ms"],TimelineInk.Inv),long.Parse(a["alive_to_ms"],TimelineInk.Inv))).OrderBy(a=>a.Item1).ToList();
   guids.Add(guid);players.Add(new TimelinePlayer($"{agent} · {team} · #{guid}",TimelineInk.TeamColor(team),team,p.GetProperty("kills").GetInt32(),p.GetProperty("deaths").GetInt32(),spans,rec,AgentInferred:known,TeamInferred:true,Codename:codename));
  }
  int Index(int guid)=>guids.IndexOf(guid);
  var rounds=Csv(Path.Combine(folder,"rounds.csv")).Select(r=>new TimelineRound(int.Parse(r["round"],TimelineInk.Inv),long.Parse(r["buy_start_ms"],TimelineInk.Inv),long.Parse(r["end_ms"],TimelineInk.Inv))).ToList();
  var killRows=Csv(Path.Combine(folder,"kills.csv"));var markers=new List<TimelineMarker>();
  foreach(var k in killRows){var head=k["region"]=="headshot";markers.Add(new(long.Parse(k["time_ms"],TimelineInk.Inv),Index(int.Parse(k["killer_char"],TimelineInk.Inv)),Index(int.Parse(k["victim_char"],TimelineInk.Inv)),MatchEventKind.Kill,head?$"{k["weapon_display_inferred"]} · headshot":k["weapon_display_inferred"]));}
  var raw=rootEl.GetProperty("markers").EnumerateArray().ToList();var jsonKills=raw.Where(m=>m.GetProperty("kind").GetString()=="kill").ToList();
  var agree=jsonKills.Count==killRows.Count&&jsonKills.Zip(killRows).All(z=>z.First.GetProperty("t_ms").GetInt64().ToString(TimelineInk.Inv)==z.Second["time_ms"]&&z.First.GetProperty("killer").GetInt32().ToString(TimelineInk.Inv)==z.Second["killer_char"]&&z.First.GetProperty("victim").GetInt32().ToString(TimelineInk.Inv)==z.Second["victim_char"]&&z.First.GetProperty("weapon").GetString()==z.Second["weapon_display_inferred"]&&z.First.GetProperty("headshot").GetBoolean()==(z.Second["region"]=="headshot"));
  foreach(var m in raw)
  {
   var kind=m.GetProperty("kind").GetString();var t=m.GetProperty("t_ms").GetInt64();if(kind is not ("spike_planted" or "spike_defused" or "ultimate"))continue;var who=m.GetProperty("who").GetInt32();var i=Index(who);
   markers.Add(new(t,i,-1,kind=="spike_planted"?MatchEventKind.SpikePlant:kind=="spike_defused"?MatchEventKind.SpikeDefuse:MatchEventKind.Ultimate,i<0?$"by non-player actor #{who}":""));
  }
  // coverage for the evidence render: POV + weapon = the 16 validated windows; camera only = the recording player's alive intervals minus
  // those windows (an approximation for the render; the app takes PovBands from MatchData)
  var windows=rootEl.GetProperty("windows").EnumerateArray().Select(w=>(w[0].GetInt64(),w[1].GetInt64())).OrderBy(w=>w.Item1).ToList();var coverage=new List<TimelineBand>();
  foreach(var (s,e) in players[recording].Alive){var at=s;foreach(var (ws,we) in windows.Where(w=>w.Item2>s&&w.Item1<e)){if(ws>at)coverage.Add(new(at,ws,PovKind.CameraOnly));at=Math.Max(at,we);}if(at<e)coverage.Add(new(at,e,PovKind.CameraOnly));}
  coverage.AddRange(windows.Select(w=>new TimelineBand(w.Item1,w.Item2,PovKind.CameraAndWeapon)));
  var facts=new Dictionary<string,object>{["players"]=players.Count,["kills_csv"]=killRows.Count,["kills_json_agree_with_csv"]=agree,["rounds"]=rounds.Count,["spike_plants"]=markers.Count(m=>m.Kind==MatchEventKind.SpikePlant),
   ["spike_defuses"]=markers.Count(m=>m.Kind==MatchEventKind.SpikeDefuse),["ultimates"]=markers.Count(m=>m.Kind==MatchEventKind.Ultimate),["windows"]=windows.Count,["alive_intervals"]=alive.Count,
   ["inputs_sha256"]=new Dictionary<string,string>{["timeline_markers.json"]=Sha(markersPath),["kills.csv"]=Sha(Path.Combine(folder,"kills.csv")),["rounds.csv"]=Sha(Path.Combine(folder,"rounds.csv")),["alive_intervals.csv"]=Sha(Path.Combine(folder,"alive_intervals.csv"))}};
  return new(players,guids,rounds,markers,coverage.OrderBy(b=>b.StartMs).ToList(),recording,facts);
 }
 internal static void Lay(FrameworkElement el,double width){el.Measure(new Size(width,double.PositiveInfinity));el.Arrange(new Rect(0,0,width,Math.Ceiling(el.DesiredSize.Height)));el.UpdateLayout();}
 internal static (string Path,string Sha,int Width,int Height) Png(FrameworkElement el,double width,string path)
 {
  Lay(el,width);var h=(int)Math.Ceiling(el.ActualHeight);var rtb=new RenderTargetBitmap((int)width,h,96,96,PixelFormats.Pbgra32);rtb.Render(el);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(rtb));
  using(var s=File.Create(path))enc.Save(s);return(path,Sha(path),(int)width,h);
 }
 internal static byte[] Pixels(FrameworkElement el,double width){Lay(el,width);var h=(int)Math.Ceiling(el.ActualHeight);var rtb=new RenderTargetBitmap((int)width,h,96,96,PixelFormats.Pbgra32);rtb.Render(el);var px=new byte[(int)width*h*4];rtb.CopyPixels(px,(int)width*4,0);return px;}
 internal static uint At(byte[] px,int width,double x,double y){var i=((int)y*width+(int)x)*4;return (uint)(px[i+3]<<24|px[i+2]<<16|px[i+1]<<8|px[i]);}
 static MouseButtonEventArgs Button(MouseButton b,RoutedEvent ev,int clicks)
 {
  var a=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,b){RoutedEvent=ev};
  typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.GetSetMethod(true)!.Invoke(a,[clicks]);return a;
 }
 internal static bool Down(UIElement el,MouseButton b,Point p,int clicks=1){cursor=p;var a=Button(b,UIElement.MouseDownEvent,clicks);el.RaiseEvent(a);return a.Handled;}
 internal static bool Up(UIElement el,MouseButton b,Point p){cursor=p;var a=Button(b,UIElement.MouseUpEvent,1);el.RaiseEvent(a);return a.Handled;}
 internal static void Move(UIElement el,Point p){cursor=p;el.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=UIElement.MouseMoveEvent});}
 internal static bool Wheel(UIElement el,Point p,int delta){cursor=p;var a=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=UIElement.MouseWheelEvent};el.RaiseEvent(a);return a.Handled;}
 internal static void Click(UIElement el,Point p,MouseButton b=MouseButton.Left){Down(el,b,p);Up(el,b,p);}
 static CameraKey Key(long ms,double fov=90)=>new(){Id=Guid.NewGuid().ToString(),TimeMs=ms,X=6284,Y=3787,Z=417,Yaw=-110,Pitch=9,Roll=0,Fov=fov};
 static CameraKey Copy(CameraKey k)=>new(){Id=k.Id,TimeMs=k.TimeMs,X=k.X,Y=k.Y,Z=k.Z,Yaw=k.Yaw,Pitch=k.Pitch,Roll=k.Roll,Fov=k.Fov,Cut=k.Cut};
 public static void Run(string root,string? dataFolder=null)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Timeline verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<Dictionary<string,object>>();var renders=new List<Dictionary<string,object>>();var failed=0;
  void Check(bool ok,string name,string detail=""){checks.Add(new(){["name"]=name,["passed"]=ok,["detail"]=detail});if(!ok)failed++;}
  foreach(var name in TimelineInteractionVerification.Run())Check(true,name);
  void Render(FrameworkElement el,double width,string file,string what){var r=Png(el,width,Path.Combine(root,file));renders.Add(new(){["file"]=file,["what"]=what,["width"]=r.Width,["height"]=r.Height,["sha256"]=r.Sha});}
  var folder=dataFolder??DefaultData;var f=Load(folder);var rec=f.Recording;int I(int guid)=>f.Guids.IndexOf(guid);
  Check(f.Players.Count==10&&(int)f.Facts["kills_csv"]==70&&f.Rounds.Count==9,"Real data: 10 players, 70 kills (kills.csv), 9 rounds (rounds.csv)",$"players {f.Players.Count}, kills {f.Facts["kills_csv"]}, rounds {f.Rounds.Count}");
  Check((bool)f.Facts["kills_json_agree_with_csv"],"timeline_markers.json and kills.csv agree on every kill (time, killer, victim, weapon, headshot)");
  Check(f.Players.Sum(p=>p.Kills)==70&&f.Players.Sum(p=>p.Deaths)==70,"Per-player K/D sums to 70 kills and 70 deaths");
  Check(rec>=0&&f.Guids[rec]==1510&&f.Players[rec].Kills==2&&f.Players[rec].Deaths==6,"Recording player is #1510 (Gekko, team B) with K/D 2/6");
  var iris=I(1646);Check(iris>=0&&f.Players[iris].CodenameOnly&&f.Players.Count(p=>p.CodenameOnly)==1&&f.Players.All(p=>p.TeamInferred)&&f.Players.Where((p,i)=>i!=iris).All(p=>p.AgentInferred&&p.Codename.Length>0),
   "Fixture flags: 9 agent display names inferred from codenames, Iris #1646 codename only, every team inferred",string.Join(" | ",f.Players.Select(p=>$"{p.Label} agent {(p.CodenameOnly?"codename":p.AgentInferred?"inferred":"recorded")}")));
  var log=new List<string>();
  var seq=new SequencerTimeline{CoverageVisible=true,PointerForChecks=()=>cursor};
  seq.Scrub+=ms=>log.Add($"Scrub:{ms}");seq.KeyClicked+=i=>log.Add($"KeyClicked:{i}");seq.KeyMoved+=(i,ms)=>log.Add($"KeyMoved:{i}:{ms}");seq.KeyContext+=i=>log.Add($"KeyContext:{i}");
  TimelineMarker? clicked=null;seq.MarkerClicked+=m=>{clicked=m;log.Add($"MarkerClicked:{m.TimeMs}");};seq.PlayerSelected+=i=>log.Add($"PlayerSelected:{i}");
  long[] keyTimes=[459000,461500,463000,465200,467000,469500];var keys=keyTimes.Select((t,i)=>Key(t,90+i*2)).ToList();
  seq.SetRange(0,1016006,true);seq.SetMatch(f.Rounds,f.Players,f.Markers,rec);seq.SetCoverage(f.Coverage,"POV · Gekko #1510");seq.SetKeys(keys,"Shot camera",1);seq.Playhead=462000;
  Lay(seq,1600);double Lane(string kind,int player=-1){var l=seq.LaneForChecks(kind,player)??throw new InvalidOperationException("Missing lane "+kind);return l.Top+l.Height/2;}
  const double collapsed=SequencerTimeline.RulerHeight+SequencerTimeline.RoundsHeight+SequencerTimeline.KillsHeight+SequencerTimeline.CoverageHeight+SequencerTimeline.RowHeight+SequencerTimeline.BottomPad;
  Check(Math.Abs(seq.DesiredSize.Height-collapsed)<.01,"MeasureOverride returns the needed height (ruler + Rounds + Kills + coverage + keys)",$"{seq.DesiredSize.Height} vs {collapsed}");
  Check(seq.ViewStart==0&&seq.ViewEnd==1016006,"SetRange(fit) shows the whole match 0–1,016,006 ms",$"{seq.ViewStart}–{seq.ViewEnd}");
  Render(seq,1600,"timeline-match-collapsed.png","Whole match, players collapsed, selected = recording player #1510");
  Check(seq.KillsCaptionForChecks=="2 kills · 6 deaths"&&seq.SelectedHeaderForChecks.StartsWith("Gekko #1510"),"The selected-player header names the player and spells out their kills/deaths",seq.SelectedHeaderForChecks);
  Move(seq,new Point(40,Lane("Kills")));var killsTip=seq.HoverText??"";
  Check(killsTip.Contains("Only this player's kills and deaths")&&killsTip.Contains("Agent names and teams inferred")&&killsTip.Contains("Person names are not decoded"),"Selected-event header explains strict scope and retains the selected player's evidence notes",killsTip.Replace("\n"," / "));
  Check(seq.LabelsDrawn.Count>=5&&seq.LabelsDrawn.All(l=>l.StartsWith("Kill:")||l.StartsWith("Death:"))&&!seq.LabelsDrawn.Any(l=>l.Contains("›")),"Whole-match labels use selected-perspective Kill/Death text and explicit counts for clusters",string.Join(" | ",seq.LabelsDrawn));
  Check(seq.SelectedEventsForChecks.Any(e=>e.Label=="Kill: Iso")&&seq.SelectedEventsForChecks.Any(e=>e.Label=="Death: Sova"),"Kill and death labels name the counterparty from the selected player's perspective","");
  var byTime=f.Markers.Where(m=>m.Kind==MatchEventKind.Kill).OrderBy(m=>m.TimeMs).ToList();var involved=byTime.Where(m=>m.Player==rec||m.OtherPlayer==rec).ToList();var close=involved.Zip(involved.Skip(1)).First(z=>z.Second.TimeMs-z.First.TimeMs<2000);
  Move(seq,new Point(seq.XForChecks((close.First.TimeMs+close.Second.TimeMs)/2d),Lane("Kills")+6));
  Check((seq.HoverText??"").Contains("events here · zoom in to separate"),"Hover over overlapping kill markers lists them and suggests zooming in",seq.HoverText?.Replace("\n"," / ")??"");
  Render(seq,1600,"timeline-match-hover-cluster.png","Whole match, hover over two kills less than 2 s apart");
  var dedupe=new SequencerTimeline{CoverageVisible=true,AllKillsVisible=true};dedupe.SetMatch(f.Rounds,f.Players,[..f.Markers,..byTime.Select(m=>new TimelineMarker(m.TimeMs+12,m.OtherPlayer,m.Player,MatchEventKind.Death,m.Label))],rec);var withDeaths=dedupe.KillMarksForChecks;
  dedupe.SetMatch(f.Rounds,f.Players,[..f.Markers,new TimelineMarker(5000,0,-1,MatchEventKind.Death,"world")],rec);
  Check(withDeaths==70&&dedupe.KillMarksForChecks==71,"A Death marker that repeats a Kill is drawn once; a Death without a Kill (world) is still drawn",$"{withDeaths} / {dedupe.KillMarksForChecks}");
  // Reproduce a fixed Iso 7/6 timeline state with the actual bundled display-name mapping and exact recorded events.
  var userMatch=MatchData.LoadBundled();var iso=userMatch.Players.Single(p=>p.AgentName=="Iso").Index;var jett=userMatch.Players.Single(p=>p.CharacterGuid==866).Index;
  var userSeq=new SequencerTimeline{PointerForChecks=()=>cursor};userSeq.SetRange(0,userMatch.DurationMs,true);userSeq.SetMatch(TimelineFeed.Rounds(userMatch),TimelineFeed.Players(userMatch),TimelineFeed.Markers(userMatch),jett);userSeq.SetKeys([],"Camera 1",-1);userSeq.AllKillsVisible=true;userSeq.SelectedPlayer=iso;
  var isoExpected=userMatch.Kills.Where(k=>k.Killer==iso||k.Victim==iso).ToArray();var isoEvents=userSeq.SelectedEventsForChecks;
  f.Facts["iso_selected_events"]=isoEvents.Select(e=>new{e.TimeMs,e.Killer,e.Victim,e.Kind,e.Label,ColorArgb=$"{e.Color:X8}"}).ToArray();f.Facts["iso_match_data_sha256"]=MatchData.MatchDataSha256;
  Check(isoEvents.Count==13&&isoEvents.Count(e=>e.Kind=="Kill")==7&&isoEvents.Count(e=>e.Kind=="Death")==6&&isoEvents.Select(e=>(e.TimeMs,e.Killer,e.Victim)).SequenceEqual(isoExpected.Select(k=>(k.TimeMs,k.Killer,k.Victim))),"All-events on then selecting Iso retains exactly his 7 kills and 6 deaths with original times/participants");
  Check(userSeq.VisibleKillMarksForChecks==13&&userSeq.MatchEventMarksForChecks==70&&userSeq.LaneForChecks("MatchEvents") is not null&&userSeq.SelectedHeaderForChecks=="Iso · 7 kills · 6 deaths","Global events occupy their own named lane and cannot alter Iso's selected-event count/header");
  Check(isoEvents.All(e=>e.Label.StartsWith(e.Kind+": ")&&e.Color==(e.Kind=="Kill"?SequencerTimeline.KillArgb:SequencerTimeline.DeathArgb))&&isoEvents.Any(e=>e.TimeMs==77639&&e.Label=="Death: Miks")&&isoEvents.Any(e=>e.TimeMs==248774&&e.Label=="Kill: Jett"),"Iso labels say Kill: Jett / Death: Miks and use teal kills/red deaths independent of team");
  Lay(userSeq,1600);double UserLane(string kind){var row=userSeq.LaneForChecks(kind)!.Value;return row.Top+row.Height/2;}
  Move(userSeq,new Point(20,UserLane("MatchEvents")));Check((userSeq.HoverText??"").StartsWith("Match events"),"The separate global lane is explicitly identified as Match events");
  var unrelated=userMatch.Kills.First(k=>k.Killer!=iso&&k.Victim!=iso&&isoExpected.All(e=>Math.Abs(e.TimeMs-k.TimeMs)>2000));userSeq.Fit(unrelated.TimeMs-1000,unrelated.TimeMs+1000);Lay(userSeq,1600);
  Move(userSeq,new Point(userSeq.XForChecks(unrelated.TimeMs),UserLane("Kills")));Check(userSeq.HoverText is null,"An unrelated kill is neither rendered nor hit-tested in Iso's lane even with Match events enabled");
  Move(userSeq,new Point(userSeq.XForChecks(unrelated.TimeMs),UserLane("MatchEvents")));Check(userSeq.HoverText is not null,"The same recorded unrelated kill remains reachable in the separate Match events lane");
  userSeq.AllKillsVisible=false;userSeq.Fit(0,userMatch.DurationMs);Render(userSeq,1600,"timeline-iso-match-strict.png","Iso's strict 7-kill / 6-death match overview with explicit cluster counts");
  Check(userSeq.LaneForChecks("MatchEvents") is null&&userSeq.VisibleKillMarksForChecks==13&&userSeq.LabelsDrawn.All(l=>l.StartsWith("Kill:")||l.StartsWith("Death:")),"Disabling Match events removes its lane without changing selected events or their explicit labels");
  Move(userSeq,new Point(userSeq.XForChecks((508441+525654+535488+540377)/4d),UserLane("Kills")-10));Check(userSeq.LabelsDrawn.Contains("Kill: 4")&&(userSeq.HoverText??"").StartsWith("4 events here")&&!(userSeq.HoverText??"").Contains("›"),"Iso's four clustered Round 4 kills have an explicit count and a hover card listing all four selected-perspective events");Render(userSeq,1600,"timeline-iso-four-kills-cluster.png","Hovering Iso's explicit four-kill overview label");
  userSeq.Fit(173857,300654);Render(userSeq,1600,"timeline-iso-round2.png","Iso in Round 2: Kill: Jett and Death: Gekko #1510");Check(userSeq.LabelsDrawn.Contains("Kill: Jett")&&userSeq.LabelsDrawn.Contains("Death: Gekko #1510"),"Round view separates Iso's kill of Jett from his death to Gekko");
  foreach(var expectedEvent in isoEvents)
  {
   userSeq.Fit(expectedEvent.TimeMs-1000,expectedEvent.TimeMs+1000);Lay(userSeq,1600);Move(userSeq,new Point(0,0));var eventPixels=Pixels(userSeq,1600);var row=userSeq.LaneForChecks("Kills")!.Value;
   Check(userSeq.LabelsDrawn.Contains(expectedEvent.Label)&&At(eventPixels,1600,Math.Floor(userSeq.XForChecks(expectedEvent.TimeMs)),row.Top+22)==expectedEvent.Color,$"Iso {expectedEvent.Kind.ToLowerInvariant()} at {expectedEvent.TimeMs} ms renders the exact counterparty label and semantic tick color");
  }
  userSeq.Fit(67639,87639);Lay(userSeq,1600);Move(userSeq,new Point(userSeq.XForChecks(77639),UserLane("Kills")));Check((userSeq.HoverText??"").StartsWith("Iso died to Miks")&&!(userSeq.HoverText??"").Contains("›"),"The death hover explicitly says Iso died to Miks without a generic killer/victim arrow");Render(userSeq,1600,"timeline-iso-death-detail.png","20-second view of Iso's recorded death to Miks");
  userSeq.SelectedPlayer=jett;Check(userSeq.SelectedEventsForChecks.All(e=>e.Color==(e.Kind=="Kill"?SequencerTimeline.KillArgb:SequencerTimeline.DeathArgb)),"Changing to the other team preserves the same kill/death color meanings");
  // Player rows are explicit detail tracks, never an incidental click on the selected-player header.
  Click(seq,new Point(40,Lane("Kills")));Lay(seq,1600);Check(!seq.PlayersExpanded&&log.Count==0,"The selected-player header cannot reveal other players or scrub",string.Join(",",log));seq.PlayersExpanded=true;Lay(seq,1600);
  Check(seq.PlayersExpanded&&Math.Abs(seq.DesiredSize.Height-(collapsed+10*SequencerTimeline.PlayerHeight))<.01,"Explicit player-row toggle grows the timeline by exactly ten rows",$"{seq.DesiredSize.Height}");
  var order=TimelineInk.TeamOrder(f.Players);var rowTops=order.Select(i=>seq.LaneForChecks("Player",i)!.Value.Top).ToList();
  Check(rowTops.SequenceEqual(rowTops.Order())&&order.Take(5).All(i=>f.Players[i].Team=='A'),"Player rows: team A first, then team B, below the Kills row");
  Render(seq,1600,"timeline-match-expanded.png","Whole match, one row per player (team bar, agent, K/D; alive bars, kills ▲, deaths ✕, ultimates ◇, plants)");
  // round 2: the recording player's kill (259.577 s) and death (260.859 s) separate
  seq.Fit(173857,293434);Lay(seq,1600);log.Clear();
  var kill=f.Markers.Single(m=>m.TimeMs==259577&&m.Kind==MatchEventKind.Kill);var death=f.Markers.Single(m=>m.TimeMs==260859&&m.Kind==MatchEventKind.Kill);
  Move(seq,new Point(seq.XForChecks(259577),Lane("Kills")+4));var hover=seq.HoverText??"";
  Check(hover.Contains("Gekko #1510 killed Iso · A · #1204")&&hover.Contains("Sheriff · headshot")&&hover.Contains("4:19.577")&&hover.Contains("R2"),"Hover describes the selected player killing the counterparty, with weapon, headshot, time and round",hover.Replace("\n"," / "));
  Check(hover.Contains("Agent names and teams inferred"),"The kill hover card carries the 'Agent names and teams inferred' line",hover.Replace("\n"," / "));
  Render(seq,1600,"timeline-round2-hover-kill.png","Round 2, hover card on #1510's Sheriff headshot kill");
  Click(seq,new Point(seq.XForChecks(259577)+2,Lane("Kills")));
  Check(ReferenceEquals(clicked,kill)&&log.SequenceEqual(["MarkerClicked:259577"]),"Click on a kill marker raises MarkerClicked with that marker and does not scrub",string.Join(",",log));
  log.Clear();clicked=null;Click(seq,new Point(seq.XForChecks(260859)-1,Lane("Player",rec)));
  Check(ReferenceEquals(clicked,death)&&log.SequenceEqual(["MarkerClicked:260859"]),"Click on a death ✕ in the player's own row raises MarkerClicked with the kill that killed them",string.Join(",",log));
  log.Clear();var emptyX=seq.XForChecks(200000);Click(seq,new Point(emptyX,Lane("Coverage")));var expect=(long)Math.Round(seq.MsForChecks(emptyX));
  Check(log.SequenceEqual([$"Scrub:{expect}"]),"Left click on empty track scrubs to the time under the cursor (exactly one Scrub)",string.Join(",",log));
  log.Clear();var x1=seq.XForChecks(210000);var x2=seq.XForChecks(230000);Down(seq,MouseButton.Left,new Point(x1,Lane("Rounds")));Move(seq,new Point(x2,Lane("Rounds")));Up(seq,MouseButton.Left,new Point(x2,Lane("Rounds")));
  Check(log.SequenceEqual([$"Scrub:{(long)Math.Round(seq.MsForChecks(x1))}",$"Scrub:{(long)Math.Round(seq.MsForChecks(x2))}"]),"Left-drag on empty track scrubs continuously",string.Join(",",log));
  log.Clear();clicked=null;Down(seq,MouseButton.Left,new Point(seq.XForChecks(259577),Lane("Kills")));Move(seq,new Point(seq.XForChecks(259577)+40,Lane("Kills")));Up(seq,MouseButton.Left,new Point(seq.XForChecks(259577)+40,Lane("Kills")));
  Check(log.Count==1&&log[0].StartsWith("Scrub:")&&clicked is null,"Dragging off a marker turns into a scrub, not a marker click",string.Join(",",log));
  // header click selects a player
  log.Clear();var reyna=I(760);Click(seq,new Point(60,Lane("Player",reyna)));
  Check(log.SequenceEqual([$"PlayerSelected:{reyna}"])&&seq.SelectedPlayer==reyna,"Clicking a player row header raises PlayerSelected(index) and highlights it",string.Join(",",log));
  Lay(seq,1600);Render(seq,1600,"timeline-round2-selected-reyna760.png","Round 2 with Reyna #760 selected (her kills ▲ / deaths ✕ emphasised)");
  log.Clear();var irisY=Lane("Player",iris);Down(seq,MouseButton.Left,new Point(60,irisY),1);Up(seq,MouseButton.Left,new Point(60,irisY));Down(seq,MouseButton.Left,new Point(60,irisY),2);Up(seq,MouseButton.Left,new Point(60,irisY));
  Check(log.SequenceEqual([$"PlayerSelected:{iris}"])&&seq.SelectedPlayer==iris,"Double-click on a player header selects that player once",string.Join(",",log));
  Move(seq,new Point(60,irisY));var irisHead=seq.HoverText??"";
  Check(irisHead.Contains("Iris: recorded agent codename; display name unknown offline")&&irisHead.Contains("Team B: inferred, not recorded")&&!irisHead.Contains("display name inferred"),"Iris's row header hover: recorded codename, display name unknown, team inferred",irisHead.Replace("\n"," / "));
  Move(seq,new Point(60,Lane("Player",I(658))));var sovaHead=seq.HoverText??"";
  Check(sovaHead.Contains("Sova: display name inferred from agent codename Hunter")&&sovaHead.Contains("Team A: inferred, not recorded")&&sovaHead.Contains("Person names are not decoded"),"Sova's row header hover: display name inferred from codename Hunter, team inferred",sovaHead.Replace("\n"," / "));
  seq.SelectedPlayer=I(1204);seq.Fit(70000,85000);Lay(seq,1600);Move(seq,new Point(seq.XForChecks(77639),Lane("Kills")+4));var irisKill=seq.HoverText??"";
  Check(irisKill.Contains("Iso died to Iris · B · #1646")&&irisKill.Contains("Agent names and teams inferred · Iris = codename, display name unknown"),"Iso's death hover marks the historical fixture's Iris as a codename and the other agent/team as inferred",irisKill.Replace("\n"," / "));
  Render(seq,1600,"timeline-round1-hover-iris-kill.png","Round 1, hover on Iris #1646's kill (codename-only agent, expanded rows)");
  seq.SelectedPlayer=rec;
  // keys: click, drag, snap, right-click, tiny drag
  seq.Fit(456000,472000);Lay(seq,1600);log.Clear();var ky=Lane("Keys");
  Click(seq,new Point(seq.XForChecks(461500)+3,ky));Check(log.SequenceEqual(["KeyClicked:1"]),"Click on a key raises KeyClicked(index) only",string.Join(",",log));
  log.Clear();var from=seq.XForChecks(465200);var to=from+90;var want=(long)Math.Round(seq.MsForChecks(to));
  Down(seq,MouseButton.Left,new Point(from,ky));Move(seq,new Point(from+30,ky));Move(seq,new Point(to,ky));Render(seq,1600,"timeline-key-drag.png","Dragging key 4 (ghost line and time label)");
  Up(seq,MouseButton.Left,new Point(to,ky));
  Check(log.SequenceEqual([$"KeyMoved:3:{want}"]),"Dragging a key raises KeyMoved(index, time under the cursor) and no Scrub/KeyClicked",string.Join(",",log)+$" expected {want}");
  log.Clear();seq.Playhead=467800;var snapFrom=seq.XForChecks(467000);Down(seq,MouseButton.Left,new Point(snapFrom,ky));Move(seq,new Point(snapFrom+20,ky));Up(seq,MouseButton.Left,new Point(seq.XForChecks(467800)+3,ky));
  Check(log.SequenceEqual(["KeyMoved:4:467800"]),"A key dropped within 5 px of the playhead snaps to the playhead time",string.Join(",",log));
  log.Clear();var bx=Math.Round(seq.XForChecks(463000));void Wobble(double px){Down(seq,MouseButton.Left,new Point(bx,ky));Move(seq,new Point(bx+px,ky));Up(seq,MouseButton.Left,new Point(bx+px,ky));}
  Wobble(2);Wobble(3);Wobble(4);var w4=(long)Math.Round(seq.MsForChecks(bx+4));
  Check(log.SequenceEqual(["KeyClicked:2","KeyClicked:2",$"KeyMoved:2:{w4}"]),"A key press that moves up to 3 px (2 px, 3 px) is a click; 4 px moves the key",string.Join(",",log));
  // the key list changes while a key is pressed (AddKey / delete / undo mid-drag): the gesture follows the pressed key by its id
  log.Clear();var moving=keys.Select(Copy).ToList();seq.SetKeys(moving,"Shot camera",1);from=seq.XForChecks(465200);to=from+90;want=(long)Math.Round(seq.MsForChecks(to));
  Down(seq,MouseButton.Left,new Point(from,ky));Move(seq,new Point(to,ky));seq.SetKeys([Key(457000),..moving],"Shot camera",2);Up(seq,MouseButton.Left,new Point(to,ky));
  Check(log.SequenceEqual([$"KeyMoved:4:{want}"]),"A key inserted before the dragged key mid-drag (SetKeys): KeyMoved names the dragged key's new index 4, not its old index 3",string.Join(",",log)+$" expected KeyMoved:4:{want}");
  log.Clear();var live=keys.Select(Copy).ToList();seq.SetKeys(live,"Shot camera",1);Down(seq,MouseButton.Left,new Point(from,ky));Move(seq,new Point(to,ky));live.Insert(0,Key(456500));live.Insert(0,Key(456000));Up(seq,MouseButton.Left,new Point(to,ky));
  Check(log.SequenceEqual([$"KeyMoved:5:{want}"]),"The caller's key list mutated in place mid-drag, before any SetKeys: KeyMoved still names the dragged key (index 5)",string.Join(",",log)+$" expected KeyMoved:5:{want}");
  log.Clear();var gone=keys.Select(Copy).ToList();seq.SetKeys(gone,"Shot camera",1);Down(seq,MouseButton.Left,new Point(from,ky));Move(seq,new Point(to,ky));seq.SetKeys([..gone.Where(k=>k.TimeMs!=465200)],"Shot camera",1);
  Move(seq,new Point(to+20,ky));Up(seq,MouseButton.Left,new Point(to+20,ky));
  Check(log.Count==0,"The dragged key deleted mid-drag: the drag ends with no KeyMoved, KeyClicked or Scrub",string.Join(",",log));
  log.Clear();var ctx=keys.Select(Copy).ToList();seq.SetKeys(ctx,"Shot camera",1);var cx=seq.XForChecks(463000);Down(seq,MouseButton.Right,new Point(cx,ky));seq.SetKeys([Key(457000),..ctx],"Shot camera",1);Up(seq,MouseButton.Right,new Point(cx,ky));
  seq.SetKeys(ctx,"Shot camera",1);Down(seq,MouseButton.Right,new Point(cx,ky));seq.SetKeys([..ctx.Where(k=>k.TimeMs!=463000)],"Shot camera",1);Up(seq,MouseButton.Right,new Point(cx,ky));
  Check(log.SequenceEqual(["KeyContext:3"]),"Right-click on a key while a key is inserted before it raises KeyContext with its new index 3; a deleted key raises nothing",string.Join(",",log));
  seq.SetKeys(keys,"Shot camera",1);Lay(seq,1600);
  log.Clear();var v0=(seq.ViewStart,seq.ViewEnd);Click(seq,new Point(seq.XForChecks(463000)-2,ky),MouseButton.Right);
  Check(log.SequenceEqual(["KeyContext:2"])&&(seq.ViewStart,seq.ViewEnd)==v0,"Right-click on a key raises KeyContext(index) and does not pan",string.Join(",",log));
  // right-drag pans
  log.Clear();v0=(seq.ViewStart,seq.ViewEnd);var span=v0.ViewEnd-v0.ViewStart;var shift=200/seq.TrackWidthForChecks*span;
  Down(seq,MouseButton.Right,new Point(900,Lane("Kills")));Move(seq,new Point(1000,Lane("Kills")));Move(seq,new Point(1100,Lane("Kills")));Up(seq,MouseButton.Right,new Point(1100,Lane("Kills")));
  Check(Math.Abs(seq.ViewStart-(v0.ViewStart-shift))<1e-6&&Math.Abs(seq.ViewEnd-seq.ViewStart-span)<1e-6&&log.Count==0,"Right-drag pans the view by the dragged distance with no Scrub/marker/key event",$"start {v0.ViewStart:0.###} -> {seq.ViewStart:0.###} (expected {v0.ViewStart-shift:0.###}); events {string.Join(",",log)}");
  log.Clear();v0=(seq.ViewStart,seq.ViewEnd);Down(seq,MouseButton.Right,new Point(seq.XForChecks(463000),ky));Move(seq,new Point(seq.XForChecks(463000)+50,ky));Up(seq,MouseButton.Right,new Point(seq.XForChecks(463000)+50,ky));
  Check(log.Count==0&&seq.ViewStart<v0.ViewStart,"Right-drag that starts on a key pans and raises no KeyContext",string.Join(",",log));
  // wheel zoom around the cursor; near the playhead it anchors on the playhead
  seq.Fit(300000,700000);var viewEvents=0;void CountView()=>viewEvents++;seq.ViewChanged+=CountView;var slideSpan=seq.ViewEnd-seq.ViewStart;seq.ScrollViewTo(100000);Check(seq.ViewStart==100000&&Math.Abs(seq.ViewEnd-seq.ViewStart-slideSpan)<1e-6&&viewEvents==1&&log.Count==0,"The timeline slider moves the view without zooming, scrubbing or raising marker events",$"{seq.ViewStart}–{seq.ViewEnd}; view events {viewEvents}");seq.ScrollViewTo(-5);Check(seq.ViewStart==0,"The timeline slider stops at the start");seq.ScrollViewTo(9_000_000);Check(Math.Abs(seq.ViewEnd-seq.Max)<1e-6&&Math.Abs(seq.ViewEnd-seq.ViewStart-slideSpan)<1e-6,"The timeline slider stops at the end");seq.ViewChanged-=CountView;
  seq.Fit(300000,700000);seq.Playhead=462000;Lay(seq,1600);log.Clear();var wx=1000.0;var before=seq.MsForChecks(wx);span=seq.ViewEnd-seq.ViewStart;var handled=Wheel(seq,new Point(wx,Lane("Rounds")),120);
  Check(handled&&Math.Abs(seq.MsForChecks(wx)-before)<1e-6&&Math.Abs((seq.ViewEnd-seq.ViewStart)-span/1.25)<1e-6&&log.Count==0,"Wheel up zooms in ×1.25 and keeps the time under the cursor",$"{before:0.###} -> {seq.MsForChecks(wx):0.###}; span {span:0} -> {seq.ViewEnd-seq.ViewStart:0}");
  Wheel(seq,new Point(wx,Lane("Rounds")),-120);Check(Math.Abs((seq.ViewEnd-seq.ViewStart)-span)<1e-6&&Math.Abs(seq.MsForChecks(wx)-before)<1e-6,"Wheel down zooms back out around the same time");
  var phx=seq.XForChecks(462000);Wheel(seq,new Point(phx+6,Lane("Kills")),240);Check(Math.Abs(seq.XForChecks(462000)-phx)<1e-6,"Wheel within 8 px of the playhead zooms exactly around the playhead",$"{phx:0.###} -> {seq.XForChecks(462000):0.###}");
  // middle button is left alone (AddKey belongs to the window)
  seq.Fit(456000,472000);Lay(seq,1600);log.Clear();v0=(seq.ViewStart,seq.ViewEnd);
  var h1=Down(seq,MouseButton.Middle,new Point(seq.XForChecks(463000),ky));Move(seq,new Point(seq.XForChecks(463000)+60,ky));var h2=Up(seq,MouseButton.Middle,new Point(seq.XForChecks(463000)+60,ky));
  var h3=Down(seq,MouseButton.Middle,new Point(700,Lane("Coverage")));Move(seq,new Point(900,Lane("Coverage")));var h4=Up(seq,MouseButton.Middle,new Point(900,Lane("Coverage")));
  Check(log.Count==0&&(seq.ViewStart,seq.ViewEnd)==v0&&!h1&&!h2&&!h3&&!h4,"Middle button down/drag/up raises no event, does not pan and stays unhandled (free for AddKey)",$"events {string.Join(",",log)}; handled {h1}/{h2}/{h3}/{h4}");
  // double-click fits the round under the cursor; again -> whole match
  seq.SetRange(0,1016006,true);Lay(seq,1600);var r5=f.Rounds.Single(r=>r.Number==5);var dx=seq.XForChecks((r5.StartMs+r5.EndMs)/2);
  Down(seq,MouseButton.Left,new Point(dx,Lane("Rounds")),1);Up(seq,MouseButton.Left,new Point(dx,Lane("Rounds")));Down(seq,MouseButton.Left,new Point(dx,Lane("Rounds")),2);Up(seq,MouseButton.Left,new Point(dx,Lane("Rounds")));
  var fit5=seq.FitViewForChecks(r5.StartMs,r5.EndMs);Check(Math.Abs(seq.ViewStart-fit5.Start)<1e-6&&Math.Abs(seq.ViewEnd-fit5.End)<1e-6,"Double-click fits the round under the cursor",$"{seq.ViewStart:0}–{seq.ViewEnd:0}");
  Lay(seq,1600);Render(seq,1600,"timeline-round5-expanded.png","Round 5 (plant by #1510, defuse by Reyna #1306), expanded rows");
  Move(seq,new Point(seq.XForChecks(622565),Lane("Rounds")));var plantTip=seq.HoverText??"";
  Check(plantTip.Contains("Spike planted · Gekko · B · #1510")&&plantTip.Contains("Agent names and teams inferred"),"The plant hover card names the planter and carries the inferred line",plantTip.Replace("\n"," / "));
  Move(seq,new Point(seq.XForChecks(659434),Lane("Rounds")));var defuseTip=seq.HoverText??"";
  Check(defuseTip.Contains("Spike defused · Reyna · A · #1306")&&defuseTip.Contains("Agent names and teams inferred"),"The defuse hover card names the defuser and carries the inferred line",defuseTip.Replace("\n"," / "));
  dx=seq.XForChecks(600000);Down(seq,MouseButton.Left,new Point(dx,Lane("Kills")),2);Up(seq,MouseButton.Left,new Point(dx,Lane("Kills")));
  Check(seq.ViewStart==0&&seq.ViewEnd==1016006,"Double-click on an already fitted round goes back to the whole match",$"{seq.ViewStart}–{seq.ViewEnd}");
  // a double-click on a key itself goes to that key (KeyDoubleClicked, --verify-replace-key); empty space in the keys row fits the keys
  dx=seq.XForChecks(600000);Down(seq,MouseButton.Left,new Point(dx,ky),2);Up(seq,MouseButton.Left,new Point(dx,ky));var fitk=seq.FitViewForChecks(459000,469500);
  Check(Math.Abs(seq.ViewStart-fitk.Start)<1e-6&&Math.Abs(seq.ViewEnd-fitk.End)<1e-6,"Double-click on empty space in the keys row fits the keys",$"{seq.ViewStart:0}–{seq.ViewEnd:0}");
  // playhead moves only redraw the overlay
  seq.Fit(440000,480000);Lay(seq,1600);var renders0=seq.RenderCount;var pxA=Pixels(seq,1600);var renders1=seq.RenderCount;seq.Playhead=470000;var pxB=Pixels(seq,1600);
  var at=(int)Math.Round(seq.XForChecks(470000));Check(seq.RenderCount==renders1&&At(pxA,1600,at,Lane("Rounds")+5)!=At(pxB,1600,at,Lane("Rounds")+5),"Moving the playhead redraws only the overlay (no OnRender) and the new playhead is drawn",$"OnRender calls {renders0}->{renders1}->{seq.RenderCount}");
  Lay(seq,1600);var rc=seq.RenderCount;seq.SetKeys(keys,"Shot camera",1);seq.SetKeys([..keys.Select(Copy)],"Shot camera",1);seq.SetRange(0,1016006,false);Lay(seq,1600);var sameRenders=seq.RenderCount-rc;
  keys[5].TimeMs+=250;seq.SetKeys(keys,"Shot camera",1);Lay(seq,1600);var changedRenders=seq.RenderCount-rc;keys[5].TimeMs-=250;seq.SetKeys(keys,"Shot camera",1);Lay(seq,1600);
  Check(sameRenders==0&&changedRenders==1,"SetKeys/SetRange with unchanged contents (same list, or an equal copy) do not re-render; an in-place key time change re-renders once",$"unchanged {sameRenders}, changed {changedRenders}");
  Lay(seq,1600);Render(seq,1600,"timeline-keys-window5.png","440–480 s: coverage (POV + weapon / camera only), 6 shot keys, playhead");
  // coverage hovers: both POV kinds are a camera rebuilt from recorded position + view angles with an assumed eye height, never "recorded camera"
  var camOnly=f.Coverage.First(b=>b.Kind==PovKind.CameraOnly&&b.EndMs-b.StartMs>2000);var camWeapon=f.Coverage.First(b=>b.Kind==PovKind.CameraAndWeapon);string CovTip(TimelineBand b){seq.Fit(b.StartMs,b.EndMs);Lay(seq,1600);Move(seq,new Point(seq.XForChecks((b.StartMs+b.EndMs)/2d),Lane("Coverage")));return seq.HoverText??"";}
  var tipOnly=CovTip(camOnly);Render(seq,1600,"timeline-coverage-hover-camera-only.png","Hover on a 'POV camera only' band (camera from recorded position + view angles, eye height assumed)");var tipWeapon=CovTip(camWeapon);Move(seq,new Point(60,Lane("Coverage")));var tipHead=seq.HoverText??"";const string basis="Camera from recorded position + view angles (eye height assumed)";
  Check(tipOnly.StartsWith("POV camera only")&&tipOnly.Contains("Weapon not rebuilt")&&tipWeapon.StartsWith("POV + weapon")&&tipWeapon.Contains("weapon rebuilt")&&new[]{tipOnly,tipWeapon,tipHead}.All(t=>t.Contains(basis)&&!t.Contains("Recorded camera",StringComparison.OrdinalIgnoreCase)),
   "Coverage hovers (camera-only band, weapon band, header) say the camera comes from recorded position + view angles with an assumed eye height, not 'recorded camera'",string.Join(" || ",new[]{tipOnly,tipWeapon,tipHead}.Select(t=>t.Replace("\n"," / "))));
  seq.Fit(440000,480000);Lay(seq,1600);
  seq.PlayersExpanded=false;Lay(seq,1600);Check(Math.Abs(seq.DesiredSize.Height-collapsed)<.01,"Explicitly hiding player rows releases their measured height");
  var toggles=0;seq.PlayersExpandedChanged+=_=>toggles++;var kh=Lane("Kills");Down(seq,MouseButton.Left,new Point(40,kh),1);Up(seq,MouseButton.Left,new Point(40,kh));Down(seq,MouseButton.Left,new Point(40,kh),2);Up(seq,MouseButton.Left,new Point(40,kh));
  Check(toggles==0&&!seq.PlayersExpanded,"Double-clicking the selected-player header never reveals all-player rows",$"{toggles} toggle(s), expanded {seq.PlayersExpanded}");seq.PlayersExpanded=false;
  // pre-dolly API keeps working until integration replaces it
  var legacy=new SequencerTimeline{CoverageVisible=true,AllKillsVisible=true};legacy.SetRange(458000,472000,true);legacy.SetTracks([new ReplaySegment(458759,470228)],keys,"Shot camera",2,null);Lay(legacy,1600);
  Check(Math.Abs(legacy.DesiredSize.Height-(SequencerTimeline.RulerHeight+SequencerTimeline.CoverageHeight+SequencerTimeline.RowHeight+SequencerTimeline.BottomPad))<.01&&legacy.LaneForChecks("Coverage") is not null&&legacy.LaneForChecks("Keys") is not null,"Old SetTracks API still renders (work area, windows as POV + weapon coverage, keys row)");
  Render(legacy,1600,"timeline-legacy-settracks.png","Old SetTracks call (current NativeStageWindow) on the new control");
  var lc=legacy.RenderCount;legacy.SetTracks([new ReplaySegment(458759,470228)],[..keys.Select(Copy)],"Shot camera",2,null);Lay(legacy,1600);var legacySame=legacy.RenderCount-lc;
  legacy.SetTracks([new ReplaySegment(458759,470228)],keys,"Shot camera",2,(460000,466000));Lay(legacy,1600);var legacyRange=legacy.RenderCount-lc;
  Check(legacySame==0&&legacyRange==1,"Per-frame SetTracks with new but equal arrays does not re-render; a changed editable range does",$"unchanged {legacySame}, changed {legacyRange}");
  // keyframe lanes first: campath and Scene keys sit under Rounds; Scene property lanes open while they fit the panel, fold when they would not
  var auto=new SequencerTimeline();auto.SetRange(0,1016006,false);auto.Fit(455000,475000);auto.SetMatch(f.Rounds,f.Players,f.Markers,rec);auto.SetKeys([Key(461000),Key(468000)],"Camera",-1);auto.Playhead=464000;
  SceneLane Prop(int i)=>new("p"+i,"Property "+(i+1),[new SceneLaneKey(462000+i*300,"linear","1"),new SceneLaneKey(467000-i*300,"linear","2")],false);
  auto.VisibleHeight=160;auto.SetSceneKeys([..Enumerable.Range(0,2).Select(Prop)]);Lay(auto,1600);var autoRounds=auto.LaneForChecks("Rounds")!.Value;var autoKeys=auto.LaneForChecks("Keys")!.Value;var autoScene=auto.LaneForChecks("Scene")!.Value;
  Check(autoKeys.Top==autoRounds.Top+autoRounds.Height&&autoScene.Top==autoKeys.Top+autoKeys.Height&&auto.LaneForChecks("Kills")!.Value.Top>=auto.RowsForChecks.Where(r=>r.Lane=="SceneProperty").Max(r=>r.Top+r.Height),"Camera and Scene key lanes sit right under Rounds, above the match lanes");
  Check(auto.SceneExpanded&&!auto.SceneExpandedByUser&&auto.RowsForChecks.Count(r=>r.Lane=="SceneProperty")==2&&auto.RowsForChecks.Where(r=>r.Lane=="SceneProperty").Max(r=>r.Top+r.Height)<=160,"Scene property lanes that fit the visible height open by themselves");Render(auto,1600,"timeline-keyframes-open.png","Camera + 2 Scene properties under Rounds, lanes open (fit 160 px)");
  auto.SetSceneKeys([..Enumerable.Range(0,6).Select(Prop)]);Lay(auto,1600);autoScene=auto.LaneForChecks("Scene")!.Value;
  Check(!auto.SceneExpanded&&auto.LaneForChecks("SceneProperty") is null&&autoScene.Top+autoScene.Height<=160&&auto.SceneTimesForChecks.Length==12,"Scene property lanes that would not fit fold into the Scene keys lane, which keeps every key time in view");Render(auto,1600,"timeline-keyframes-folded.png","Camera + 6 Scene properties folded into the summary lane (160 px visible)");
  auto.ClickSceneHeaderForChecks();Lay(auto,1600);Check(auto.SceneExpanded&&auto.SceneExpandedByUser&&auto.RowsForChecks.Count(r=>r.Lane=="SceneProperty")==6,"Clicking the Scene keys header opens every property lane anyway");
  auto.SetSceneKeys([..Enumerable.Range(0,7).Select(Prop)]);auto.VisibleHeight=150;Lay(auto,1600);Check(auto.SceneExpanded,"The user's open choice holds when lanes or the panel height change");
  auto.ClickSceneHeaderForChecks();auto.SetSceneKeys([Prop(0)]);auto.VisibleHeight=400;Lay(auto,1600);Check(!auto.SceneExpanded&&auto.LaneForChecks("SceneProperty") is null,"A collapse choice holds too, even when the lanes would fit");
  var threw="";
  try
  {
   var bare=new SequencerTimeline{CoverageVisible=true,AllKillsVisible=true,PointerForChecks=()=>cursor};Lay(bare,1600);Wheel(bare,new Point(800,20),120);Wheel(bare,new Point(800,20),-120);Pixels(bare,1600);bare.Fit(0,1);
   bare.SetRange(0,50,true);Wheel(bare,new Point(800,20),120);Pixels(bare,1600);bare.Fit(10,20);Down(bare,MouseButton.Left,new Point(800,40),2);Up(bare,MouseButton.Left,new Point(800,40));
   var thin=new SequencerTimeline{CoverageVisible=true,AllKillsVisible=true,PlayersExpanded=true,PointerForChecks=()=>cursor};thin.SetRange(0,1016006,true);thin.SetMatch(f.Rounds,f.Players,f.Markers,rec);thin.SetCoverage(f.Coverage,"POV · Gekko #1510");
   thin.SetTracks([],keys,"Shot camera",1,(460000,466000));thin.SetCoverage(f.Coverage,"POV · Gekko #1510");Pixels(thin,120);Wheel(thin,new Point(60,40),120);Pixels(thin,60);
   var tinyStrip=new PlayersList();tinyStrip.SetPlayers(f.Players,rec);Pixels(tinyStrip,200);
  }
  catch(Exception error){threw=error.GetType().Name+": "+error.Message;}
  Check(threw.Length==0,"No exception before SetRange, with a range under 100 ms, or narrower than the 168 px header (wheel, fit, double-click, render)",threw);
  var narrow=new SequencerTimeline{CoverageVisible=true,AllKillsVisible=true,PlayersExpanded=true};narrow.SetRange(0,1016006,true);narrow.SetMatch(f.Rounds,f.Players,f.Markers,rec);narrow.SetCoverage(f.Coverage,"POV · Gekko #1510");narrow.SetKeys(keys,"Shot camera",-1);narrow.Playhead=462000;
  Render(narrow,1100,"timeline-match-expanded-1100.png","Minimum window width (1100 px)");
  // ---- players list
  const int listWidth=228;var strip=new PlayersList{PointerForChecks=()=>cursor};var picked=new List<int>();strip.PlayerSelected+=i=>picked.Add(i);strip.SetPlayers(f.Players,rec);strip.SetTeams(("Team A","attacks"),("Team B","defends"));Lay(strip,listWidth);
  var rects=Enumerable.Range(0,10).Select(i=>(i,r:strip.RowRectForChecks(i)!.Value)).ToList();var aEnd=rects.Where(c=>f.Players[c.i].Team=='A').Max(c=>c.r.Bottom);var bStart=rects.Where(c=>f.Players[c.i].Team=='B').Min(c=>c.r.Top);
  var inOrder=rects.OrderBy(c=>c.r.Top).ToList();
  Check(aEnd<bStart&&strip.DesiredSize.Height>=inOrder[^1].r.Bottom&&inOrder.Zip(inOrder.Skip(1)).All(z=>z.First.r.Bottom<=z.Second.r.Top)&&rects.All(c=>c.r.Width==listWidth&&c.r.Height==PlayersList.RowHeight),"Team A's rows stand above team B's, full width and without overlap",$"A ends {aEnd:0.#}, B starts {bStart:0.#}, list {strip.DesiredSize.Height:0.#} px");
  Render(strip,listWidth,"players-recording-selected.png","Players list, recording player #1510 selected (POV badge)");var sp0=Pixels(strip,listWidth);
  var reynaRect=strip.RowRectForChecks(reyna)!.Value;Move(strip,new Point(reynaRect.X+40,reynaRect.Y+12));var tipText=strip.HoverText??"";
  Check(tipText.Contains("Reyna · B · #760")&&tipText.Contains("K/D 13/6")&&tipText.Contains("inferred"),"Row hover text: label, K/D, inferred note",tipText.Replace("\n"," / "));
  Check(tipText.Contains("Reyna: display name inferred from agent codename Vampire")&&tipText.Contains("Team B: inferred, not recorded")&&tipText.Contains("Person names are not decoded"),"Row hover says the display name comes from the codename and the team is inferred",tipText.Replace("\n"," / "));
  var irisRect=strip.RowRectForChecks(iris)!.Value;Move(strip,new Point(irisRect.X+30,irisRect.Y+12));var irisTip=strip.HoverText??"";
  Check(irisTip.Contains("Iris · B · #1646")&&irisTip.Contains("Iris: recorded agent codename; display name unknown offline")&&!irisTip.Contains("display name inferred"),"Iris's row hover: recorded codename, display name unknown",irisTip.Replace("\n"," / "));
  var recRect=strip.RowRectForChecks(rec)!.Value;Move(strip,new Point(recRect.X+30,recRect.Y+12));Check((strip.HoverText??"").Contains("recording player (POV)"),"Recording player's row says POV",strip.HoverText?.Replace("\n"," / ")??"");
  Check(rects.All(c=>At(sp0,listWidth,c.r.X+13,c.r.Y+12)==At(sp0,listWidth,c.r.X+4,c.r.Y+12)),"Nothing is drawn in front of the names");
  Click(strip,new Point(reynaRect.X+40,reynaRect.Y+12));var sp1=Pixels(strip,listWidth);
  Check(picked.SequenceEqual([reyna])&&strip.Selected==reyna&&At(sp0,listWidth,reynaRect.X+4,reynaRect.Bottom-3)!=At(sp1,listWidth,reynaRect.X+4,reynaRect.Bottom-3),"Click on a row raises PlayerSelected(index) and highlights it",string.Join(",",picked));
  Render(strip,listWidth,"players-reyna760-selected.png","Reyna #760 selected");
  picked.Clear();strip.SetPlayers(f.Players,order[^1]);strip.Cycle(1);strip.Cycle(1);Check(picked.SequenceEqual([order[0],order[1]]),"Next player goes in list order and wraps from the last row to the first",string.Join(",",picked));
  picked.Clear();strip.SetPlayers(f.Players,order[0]);strip.Cycle(-1);Check(picked.SequenceEqual([order[^1]]),"Previous player wraps from the first row to the last",string.Join(",",picked));
  picked.Clear();Down(strip,MouseButton.Left,new Point(reynaRect.X+40,reynaRect.Y+12));Up(strip,MouseButton.Left,new Point(irisRect.X+40,irisRect.Y+12));Check(picked.Count==0,"Press on one row and release on another selects nothing");
  picked.Clear();var hm=Down(strip,MouseButton.Middle,new Point(reynaRect.X+40,reynaRect.Y+12));Up(strip,MouseButton.Middle,new Point(reynaRect.X+40,reynaRect.Y+12));Check(picked.Count==0&&!hm,"Middle click on the list does nothing and stays unhandled");
  var asked=new List<(int,PlayerVisibility.Command)>();strip.VisibilityRequested+=(i,c)=>asked.Add((i,c));var eye=new Point(listWidth-PlayersList.EyeWidth/2,reynaRect.Y+12);
  Move(strip,eye);var eyeTip=strip.HoverText;Click(strip,eye);strip.SetHidden([reyna]);Click(strip,eye);Check(asked.SequenceEqual([(reyna,PlayerVisibility.Command.Hide),(reyna,PlayerVisibility.Command.Show)])&&picked.Count==0&&eyeTip=="Hide this player in the picture","The eye at the end of a row hides and shows that player and does not select it",string.Join(",",asked));
  Render(strip,listWidth,"players-one-hidden.png","Reyna #760 hidden: dimmed row, struck-through eye");strip.SetHidden(null);
  // ---- folding a team
  picked.Clear();strip.SetPlayers(f.Players,rec);Lay(strip,listWidth);var openHeight=strip.DesiredSize.Height;var teamB=strip.CaptionsForChecks().Single(c=>c.Team=='B').Rect;var foldAt=new Point(60,teamB.Y+8);Click(strip,foldAt);Lay(strip,listWidth);
  Check(strip.IsFolded('B')&&!strip.IsFolded('A')&&strip.RowRectForChecks(reyna) is null&&strip.RowRectForChecks(order[0]) is not null&&Math.Abs(openHeight-strip.DesiredSize.Height-5*PlayersList.RowHeight)<.01&&picked.Count==0&&strip.Selected==rec,"A click on a team's heading folds its five rows away and selects nobody",$"{openHeight:0.#} to {strip.DesiredSize.Height:0.#} px");
  Render(strip,listWidth,"players-team-folded.png","Team B folded; its heading names the selected player");SideFolds.ReadAgainForChecks();var again=new PlayersList();again.SetPlayers(f.Players,rec);again.SetTeams(("Team A","attacks"),("Team B","defends"));Check(again.IsFolded('B'),"A folded team stays folded in a new list");
  picked.Clear();strip.SetPlayers(f.Players,order[4]);strip.Cycle(1);Check(picked.SequenceEqual([order[5]])&&strip.IsFolded('B'),"Next player also reaches players of a folded team");
  Click(strip,foldAt);Lay(strip,listWidth);Check(!strip.IsFolded('B')&&Math.Abs(openHeight-strip.DesiredSize.Height)<.01,"A second click opens the team again");strip.SetTeams(null,null);SideFolds.Set("TeamB",true);Lay(strip,listWidth);Check(strip.RowRectForChecks(reyna) is not null,"A team without a heading never folds");SideFolds.Set("TeamB",false);
  var report=new Dictionary<string,object>{["mode"]="--verify-timeline",["data_folder"]=folder,["fixture_sha256_pinned"]=true,["facts"]=f.Facts,["checks"]=checks,["passed"]=checks.Count-failed,["failed"]=failed,["renders"]=renders,
   ["input_method"]="Synthesized WPF routed events (Mouse.MouseDown/MouseUp/MouseMove/MouseWheel) raised on the controls with no PresentationSource; positions injected through PointerForChecks; ClickCount set through the internal setter for double-clicks.",
   ["not_tested"]=new[]{"Physical mouse input and mouse capture in a real window","Hover card/tooltip timing in a live window","Integration with NativeStageWindow (MatchData feed, KeyMoved -> CinematicShotEditor.MoveKey, KeyContext menu, timeline row height)","Coverage bands here are approximated from alive intervals minus the 16 windows; the app's bands come from MatchData.PovBands"}};
  File.WriteAllText(Path.Combine(root,"timeline-verification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
  if(failed>0)throw new InvalidOperationException($"{failed} timeline check(s) failed: "+string.Join("; ",checks.Where(c=>!(bool)c["passed"]).Select(c=>c["name"])));
 }
}
