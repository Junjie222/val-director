using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// --verify-studio-layout <new-dir>: no window, GPU or changes to the user's layout/project files.
static class StudioLayoutVerification
{
 public static Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio layout verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var path=Path.Combine(root,"sandbox","studio-layout.json");var contents=new Dictionary<string,TextBox>();
  StudioDockLayout Layout(){var value=new StudioDockLayout(path);foreach(var id in StudioDockState.TabIds){var box=new TextBox{Text=id};contents[id]=box;value.Register(id,id,box);}value.Restore();return value;}
  var dock=Layout();var original=contents["campaths"];original.Text="An unsaved panel edit";
  Require(dock.Location("campaths")=="right"&&dock.Location("timeline")=="bottom"&&dock.IsEmpty("left"),"Campaths starts below Camera in Details; Timeline starts below the viewport");
  Require(!File.Exists(path),"Opening the default layout does not write a settings file");
  dock.Move("campaths","left");Require(dock.Location("campaths")=="left"&&original.Text=="An unsaved panel edit","A move reparents the existing control and preserves its editing state");
  dock.Move("campaths","bottom",0);var merged=dock.Snapshot();Require(merged.Hosts["bottom"].SequenceEqual(new[]{"campaths","timeline"}),"A panel can merge into the bottom tab stack before Timeline");
  dock.Move("timeline","right",0);dock.Move("campaths","right",1);var ordered=dock.Snapshot();
  Require(ordered.Hosts["right"].Take(2).SequenceEqual(new[]{"timeline","campaths"})&&ordered.Selected["right"]=="campaths","Moving and reordering tabs selects the moved panel");
  var restored=Layout().Snapshot();Require(JsonSerializer.Serialize(restored)==JsonSerializer.Serialize(ordered),"Restart restores panel positions, tab order and selected tabs from disk");
  Require(ordered.Hosts.Values.SelectMany(x=>x).Order().SequenceEqual(StudioDockState.TabIds.Order()),"Every panel belongs to exactly one stack after cross-stack moves");
  var broken=StudioDockState.Normalize(new(){Hosts=new(){["left"]=["campaths","campaths","unknown"],["right"]=["campaths","view"]},Selected=new(){["left"]="unknown"}});
  Require(broken.Hosts["left"].SequenceEqual(new[]{"campaths"})&&broken.Hosts.Values.SelectMany(x=>x).Distinct().Count()==StudioDockState.TabIds.Length&&broken.Selected["left"]=="campaths","Damaged layouts discard unknown/duplicate tabs and recover missing panels");
  dock.Reset();Require(dock.Location("campaths")=="right"&&dock.Location("timeline")=="bottom","Reset restores the default docking arrangement");

  var match=MatchData.LoadBundled();var selected=match.RecordingPlayer;var seq=new SequencerTimeline();seq.SetRange(0,match.DurationMs,true);seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),selected);seq.SetKeys([],"Campath 1",-1);seq.SetCoverage([..match.PovBands(selected).Select(b=>new TimelineBand(b.StartMs,b.EndMs,b.Kind))],"Player POV");
  var narrowContent=new DockPanel();var narrowTransport=new StackPanel{Orientation=Orientation.Horizontal};var narrowPlay=new Button{Content="Play",Width=70};var narrowTracks=new Button{Content="Tracks",Width=80};narrowTransport.Children.Add(narrowPlay);narrowTransport.Children.Add(new Border{Width=560});narrowTransport.Children.Add(narrowTracks);DockPanel.SetDock(narrowTransport,Dock.Top);narrowContent.Children.Add(narrowTransport);
  var narrowStrip=new PlayersStrip{Height=40};narrowStrip.SetPlayers(TimelineFeed.Players(match),selected);DockPanel.SetDock(narrowStrip,Dock.Top);narrowContent.Children.Add(narrowStrip);narrowContent.Children.Add(new Border{Height=100});var narrowScroller=StudioDockLayout.ScrollableTimeline(narrowContent);
  var narrowDock=new StudioDockLayout(null);foreach(var id in StudioDockState.TabIds)narrowDock.Register(id,id,id=="timeline"?narrowScroller:new TextBlock{Text=id});narrowDock.Restore();narrowDock.Move("timeline","left");
  var narrowHost=narrowDock.Host("left");void NarrowLayout(){narrowHost.Measure(new Size(300,260));narrowHost.Arrange(new Rect(0,0,300,260));narrowHost.UpdateLayout();}NarrowLayout();
  Require(narrowScroller.ViewportWidth<=300&&narrowScroller.ScrollableWidth>400&&narrowContent.ActualWidth>=760,"A Timeline tab docked at 300 pixels scrolls its entire usable-width content");
  var nextArrow=narrowStrip.ArrowRectsForChecks().Next;Require(nextArrow.Right<=narrowContent.ActualWidth&&narrowPlay.TranslatePoint(new Point(0,0),narrowScroller).X>=0,"Player-cycle arrows fit inside the scrollable extent and Play starts in view");
  narrowScroller.ScrollToRightEnd();NarrowLayout();var nextAt=narrowStrip.TranslatePoint(nextArrow.TopLeft,narrowScroller);var tracksAt=narrowTracks.TranslatePoint(new Point(0,0),narrowScroller);
  Require(narrowScroller.HorizontalOffset>0&&nextAt.X>=0&&nextAt.X+nextArrow.Width<=narrowScroller.ViewportWidth+1&&tracksAt.X>=0&&tracksAt.X+narrowTracks.ActualWidth<=narrowScroller.ViewportWidth+1,"Scrolling the side-docked Timeline reaches the next-player arrow and far transport controls");
  var cycled=-1;narrowStrip.PlayerSelected+=i=>cycled=i;narrowStrip.Cycle(1);Require(cycled>=0&&cycled!=selected,"The scrollable side-dock player strip retains working player selection");
  narrowScroller.ScrollToLeftEnd();NarrowLayout();Require(narrowPlay.TranslatePoint(new Point(0,0),narrowScroller).X>=0&&narrowPlay.TranslatePoint(new Point(narrowPlay.ActualWidth,0),narrowScroller).X<=narrowScroller.ViewportWidth+1,"Scrolling back restores the Play control fully inside the narrow viewport");
  seq.Measure(new Size(1200,1000));var compact=seq.DesiredSize.Height;
  Require(!seq.PlayersExpanded&&!seq.CoverageVisible&&!seq.AllKillsVisible&&seq.LaneForChecks("Coverage") is null,"The default timeline hides player rows, coverage bands and unrelated kills");
  Require(compact<=148&&seq.LaneForChecks("WorkArea") is not null&&seq.LaneForChecks("Rounds") is not null&&seq.LaneForChecks("Kills") is not null&&seq.LaneForChecks("Keys") is not null,"Default timeline fits work-area markers, rounds, selected-player events and keys into 148 pixels");
  var relevant=match.Kills.Count(k=>k.Killer==selected||k.Victim==selected);Require(seq.VisibleKillMarksForChecks==relevant&&relevant<seq.KillMarksForChecks,"Default marker data is restricted to the selected player's actual kills and deaths");
  var other=Enumerable.Range(0,match.Players.Count).First(i=>i!=selected);seq.SelectedPlayer=other;Require(seq.VisibleKillMarksForChecks==match.Kills.Count(k=>k.Killer==other||k.Victim==other),"Selecting another player updates the event filter");
  seq.AllKillsVisible=true;var iso=match.Players.Single(p=>p.AgentName=="Iso").Index;seq.SelectedPlayer=iso;var isoExpected=match.Kills.Where(k=>k.Killer==iso||k.Victim==iso).ToArray();var isoEvents=seq.SelectedEventsForChecks;
  Require(seq.VisibleKillMarksForChecks==13&&isoEvents.Count(e=>e.Kind=="Kill")==7&&isoEvents.Count(e=>e.Kind=="Death")==6&&seq.MatchEventMarksForChecks==match.Kills.Count&&seq.LaneForChecks("MatchEvents") is not null,"Enabling global events then selecting Iso keeps his 7 kills / 6 deaths in a strict lane and puts all 70 kills in Match events");
  Require(isoEvents.Select(e=>(e.TimeMs,e.Killer,e.Victim)).SequenceEqual(isoExpected.Select(k=>(k.TimeMs,k.Killer,k.Victim)))&&isoEvents.Any(e=>e.Label=="Death: Miks")&&isoEvents.Any(e=>e.Label=="Kill: Jett")&&isoEvents.All(e=>e.Label.StartsWith(e.Kind+": ")&&e.Color==(e.Kind=="Kill"?SequencerTimeline.KillArgb:SequencerTimeline.DeathArgb)),"Iso's selected-perspective labels preserve exact source participants/timing and stable kill/death colors");
  seq.CoverageVisible=true;seq.PlayersExpanded=true;seq.Measure(new Size(1200,1000));Require(seq.LaneForChecks("Coverage") is not null&&Enumerable.Range(0,match.Players.Count).All(i=>seq.LaneForChecks("Player",i) is not null)&&seq.DesiredSize.Height>compact,"Explicit detail toggles reveal coverage and every player's lane");
  seq.CoverageVisible=false;seq.PlayersExpanded=false;seq.AllKillsVisible=false;seq.Measure(new Size(1200,1000));Require(seq.DesiredSize.Height==compact&&seq.LaneForChecks("MatchEvents") is null,"Turning detail tracks off releases their vertical space");
  seq.Arrange(new Rect(0,0,1200,800));seq.UpdateLayout();Require(seq.ActualHeight<=compact,"A tall dock keeps the selected timeline at its measured track height instead of drawing empty grid rows");

  var project=CineProject.CreateNew("Lens check",ReplayClip.ExpectedReplaySha256,"");var legacy=JsonNode.Parse(CineProjectStore.Serialize(project))!.AsObject();legacy.Remove("PlayerCameraFov");legacy.Remove("ShotCameraFov");var old=CineProjectStore.Parse(JsonSerializer.SerializeToUtf8Bytes(legacy));
  Require(old.PlayerCameraFov==103&&old.ShotCameraFov==103,"Older projects without lens settings reopen at the original 103-degree defaults");
  project.PlayerCameraFov=81;project.ShotCameraFov=117;var copy=CineProjectStore.Parse(CineProjectStore.Serialize(project));Require(copy.PlayerCameraFov==81&&copy.ShotCameraFov==117,"Independent Player and Shot camera fields of view survive serialization and reopen");
  foreach(var invalid in new[]{9d,151d,double.NaN,double.PositiveInfinity}){copy.PlayerCameraFov=invalid;var rejected=false;try{CineProjectStore.Validate(copy);}catch(InvalidDataException){rejected=true;}Require(rejected,"Invalid Player camera FOV is rejected: "+invalid.ToString(System.Globalization.CultureInfo.InvariantCulture));}
  File.WriteAllText(Path.Combine(root,"studio-layout-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,CompactTimelineHeight=compact,Scope="WPF controls and persistence without creating or showing a Window. Physical drag input, viewport FOV pixels and final studio appearance require separate runtime QA."},new JsonSerializerOptions{WriteIndented=true}));return Task.CompletedTask;
 }
}
