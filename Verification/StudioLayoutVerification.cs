using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// --verify-studio-layout <new-dir>: no window, GPU or changes to the user's layout/project files. The studio layout is fixed
// (Outliner | viewport | Properties over the timeline); these checks cover its panel controls, timeline and persistence.
static class StudioLayoutVerification
{
 public static Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio layout verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  // Properties: one page at a time behind named tabs; pages keep their controls and state while hidden.
  var host=new PropertiesHost();var camera=new TextBox{Text="unsaved camera edit"};var scene=new StackPanel();var look=new StackPanel();host.Add("camera","Camera",camera,"");host.Add("scene","World",scene,"");host.Add("look","Look",look,"");
  var changes=new List<string>();host.SelectionChanged+=changes.Add;
  Require(host.Selected=="camera"&&host.Ids.SequenceEqual(new[]{"camera","scene","look"}),"Properties opens on its first page and lists every page in order");
  host.Select("scene");host.Select("scene");Require(host.Selected=="scene"&&changes.SequenceEqual(new[]{"scene"}),"Selecting a page shows it once; reselecting it is a no-op");
  host.Select("camera");Require(camera.Text=="unsaved camera edit"&&ReferenceEquals(host.Page("camera"),camera),"Switching pages keeps the same controls and their unsaved state");
  host.Select("missing");Require(host.Selected=="camera","Unknown page ids are ignored");
  host.Measure(new Size(340,600));host.Arrange(new Rect(0,0,340,600));host.UpdateLayout();
  var tabs=FindAll<System.Windows.Controls.Primitives.ToggleButton>(host).Where(t=>t.Name.StartsWith("PropertiesTab",StringComparison.Ordinal)).ToArray();
  Require(tabs.Length==3&&tabs.All(t=>!t.Focusable)&&tabs.Count(t=>t.IsChecked==true)==1,"Page tabs never take keyboard focus (Space stays with playback) and exactly one is lit");
  // Value fields: drag and type, never snapping typed values, refusing out-of-range text.
  var field=new ValueField("Check",0,10,.5,1,"m");var raised=new List<double>();field.ValueChanged+=raised.Add;field.SetValue(3);
  Require(raised.Count==0&&field.Value==3,"Model updates do not echo as user edits");
  Require(field.TypeForChecks("4.26")&&field.Value==4.26&&raised.SequenceEqual(new[]{4.26}),"A typed value commits exactly");
  Require(!field.TypeForChecks("12")&&field.IsEditing&&field.Value==4.26&&!field.CommitPending(),"Out-of-range text stays as a highlighted draft and is never applied");field.Cancel();
  Require(!field.IsEditing&&field.CommitPending(),"Cancel discards the draft");

  // Layouts: what is kept on disk, and what a damaged or hand-edited file can do.
  var keysFolder=Path.Combine(root,"keys");var before=Keybinds.StorageFolder;Keybinds.StorageFolder=keysFolder;
  try
  {
   Require(StudioLayouts.Last==StudioLayout.Default&&StudioLayouts.Saved.Count==0&&!Directory.Exists(keysFolder),"Without a file the default layout is in use and nothing is written");
   var mine=StudioLayout.Default with{Left=301,Right=455,Timeline=320,Page="camera",Folded=["TeamB","KeysPart"],MomentsRow=true,Maximized=true};
   Require(StudioLayouts.KeepLast(mine) is null&&StudioLayouts.Save("  My layout ",mine) is null&&StudioLayouts.Save("Wide_picture",mine with{RightShown=false}) is null,"The last arrangement and two named layouts are written");
   StudioLayouts.Load();Require(StudioLayouts.Last.LooksLike(mine)&&StudioLayouts.Last.Maximized&&StudioLayouts.Saved.Select(s=>s.Name).SequenceEqual(new[]{"My layout","Wide_picture"})&&StudioLayouts.Find("my LAYOUT")!.LooksLike(mine)&&!StudioLayouts.Find("My layout")!.Maximized,"Both come back exactly after reading the file again, and a named layout says nothing about the window's own size");
   Require(!StudioLayouts.Find("Wide_picture")!.LooksLike(mine)&&!mine.LooksLike(mine with{Left=310})&&!mine.LooksLike(mine with{Folded=["TeamB"]})&&mine.LooksLike(mine with{Left=301.4,Folded=["KeysPart","TeamB"],Maximized=false}),"Layouts are told apart by their panels, not by rounding, order or the window's size");
   Require(StudioLayouts.Save("MY LAYOUT",mine with{Left=222}) is null&&StudioLayouts.Saved.Count==2&&StudioLayouts.Find("My layout")!.Left==222,"Saving under a name that exists replaces that layout");
   foreach(var bad in new[]{""," ","default LAYOUT","two\nlines",new string('x',StudioLayouts.MaxName+1)})Require(StudioLayouts.Save(bad,mine) is not null&&StudioLayouts.Saved.Count==2,"A layout cannot be called: "+JsonSerializer.Serialize(bad));
   Require(StudioLayouts.Delete("wide_PICTURE") is null&&StudioLayouts.Delete("not there") is null&&StudioLayouts.Saved.Count==1,"A deleted layout is gone; deleting one that is not there does nothing");
   var onDisk=File.ReadAllText(StudioLayouts.FilePath);
   using(File.Open(StudioLayouts.FilePath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
   {
    Require(StudioLayouts.KeepLast(mine with{Left=350}) is not null&&StudioLayouts.Save("Another",mine) is not null&&StudioLayouts.Delete("My layout") is not null&&StudioLayouts.Find("My layout") is not null,"While another program holds the file every change is refused and what was read before stays");
    Keybinds.StorageFolder=Path.Combine(root,"elsewhere");_=StudioLayouts.Last;Keybinds.StorageFolder=keysFolder;Require(StudioLayouts.Last==StudioLayout.Default&&StudioLayouts.Saved.Count==0&&StudioLayouts.KeepLast(mine with{Left=350}) is not null,"A start while the file is held opens with the default layout and writes nothing");
   }
   Require(File.ReadAllText(StudioLayouts.FilePath)==onDisk&&Directory.GetFiles(keysFolder).Length==1&&StudioLayouts.Find("My layout")!.Left==222,"Once the file is free again the saved layouts are back and the file was never touched");
   var secondFile=JsonNode.Parse(onDisk)!;var added=secondFile["saved"]![0]!.DeepClone();added["name"]="From the other copy";secondFile["saved"]!.AsArray().Add(added);File.WriteAllText(StudioLayouts.FilePath,secondFile.ToJsonString());
   Require(StudioLayouts.KeepLast(mine with{Left=350}) is null&&StudioLayouts.Save("Mine too",mine) is null&&StudioLayouts.Saved.Select(s=>s.Name).SequenceEqual(new[]{"MY LAYOUT","From the other copy","Mine too"}),"What a second running copy saved in the meantime is kept");
   for(var i=0;StudioLayouts.Saved.Count<StudioLayouts.MaxSaved;i++)Require(StudioLayouts.Save("Layout "+i,mine) is null,"Layout "+i+" is saved");Require(StudioLayouts.Save("One more",mine) is not null&&StudioLayouts.Save("Layout 0",mine with{Left=300}) is null,"The list stops at a length the menu can show; replacing one still works");
   File.WriteAllText(StudioLayouts.FilePath,"{\"format\":\"mvm-studio-layouts\",\"version\":1,\"last\":{\"left\":-5,\"right\":99999,\"timeline\":1,\"page\":null,\"folded\":[null,\"TeamA\",\"TeamA\"]},\"saved\":[null,{\"name\":null,\"layout\":{}},{\"name\":\"Short\",\"layout\":{}},{\"name\":\"short\",\"layout\":{\"left\":500}},{\"name\":\"None\"}]}");StudioLayouts.Load();
   Require(StudioLayouts.Last is {Left:StudioLayout.MinLeft,Right:<=1600,Timeline:StudioLayout.MinTimeline,Page:"look",Folded:["TeamA"]}&&StudioLayouts.Saved.Count==1&&StudioLayouts.Find("Short")!.LooksLike(StudioLayout.Default),"Impossible sizes are brought into range, missing values take their default and entries without a name or layout are left out");
   File.WriteAllText(StudioLayouts.FilePath,"{ not json");StudioLayouts.Load();Require(StudioLayouts.Last==StudioLayout.Default&&StudioLayouts.Saved.Count==0&&File.ReadAllText(StudioLayouts.FilePath)=="{ not json","A damaged file means the default layout and is left alone while nothing is saved");
   Require(StudioLayouts.KeepLast(StudioLayout.Default) is null&&Directory.GetFiles(keysFolder,"*.invalid").Length==1&&File.ReadAllText(StudioLayouts.FilePath).Contains(StudioLayouts.Format,StringComparison.Ordinal)&&Directory.GetFiles(keysFolder,"*.tmp").Length==0,"Saving over a damaged file keeps the damaged one beside it");
  }
  finally{Keybinds.StorageFolder=before;}

  var match=MatchData.LoadBundled();var selected=match.RecordingPlayer;var seq=new SequencerTimeline();seq.SetRange(0,match.DurationMs,true);seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),selected);seq.SetKeys([],"Camera 1",-1);seq.SetCoverage([..match.PovBands(selected).Select(b=>new TimelineBand(b.StartMs,b.EndMs,b.Kind))],"Player POV");
  // Work area lives on the ruler: the bar body slides both ends together, keeping the duration.
  seq.Measure(new Size(1200,1000));seq.Arrange(new Rect(0,0,1200,400));seq.UpdateLayout();seq.Fit(400000,500000);seq.Playhead=10;seq.SetWorkArea(new ReplayWorkArea(440000,450000));
  var areaEvents=new List<ReplayWorkArea>();seq.WorkAreaChanged+=areaEvents.Add;var mid=seq.XForChecks(445000);
  seq.DragWorkAreaForChecks(mid,mid+seq.XForChecks(460000)-seq.XForChecks(445000));
  Require(seq.WorkArea.StartMs==455000&&seq.WorkArea.EndMs==465000&&areaEvents.Count>0,"Dragging the work-area bar moves start and end together, keeping its 10 s length");
  seq.DragWorkAreaForChecks(seq.XForChecks(460000),seq.XForChecks(460000)+50000);Require(seq.WorkArea.EndMs==match.DurationMs&&seq.WorkArea.DurationMs==10000,"The bar stops at the end of the replay without shrinking");
  Require(seq.LaneForChecks("WorkArea") is {Top:SequencerTimeline.WorkBarTop}&&seq.LaneForChecks("WorkArea")!.Value.Top+seq.LaneForChecks("WorkArea")!.Value.Height<=SequencerTimeline.RulerHeight,"The work area is drawn inside the ruler, not as its own track");
  seq.Fit(0,match.DurationMs);
  seq.Measure(new Size(1200,1000));var compact=seq.DesiredSize.Height;
  Require(!seq.PlayersExpanded&&!seq.CoverageVisible&&!seq.AllKillsVisible&&seq.LaneForChecks("Coverage") is null,"The default timeline hides player rows, coverage bands and unrelated kills");
  Require(compact<=148&&seq.LaneForChecks("WorkArea") is {Top:SequencerTimeline.WorkBarTop}&&seq.LaneForChecks("Rounds") is not null&&seq.LaneForChecks("Kills") is not null&&seq.LaneForChecks("Keys") is not null,"Default timeline fits work-area markers, rounds, selected-player events and keys into 148 pixels");
  var relevant=match.Kills.Count(k=>k.Killer==selected||k.Victim==selected);Require(seq.VisibleKillMarksForChecks==relevant&&relevant<seq.KillMarksForChecks,"Default marker data is restricted to the selected player's actual kills and deaths");
  var other=Enumerable.Range(0,match.Players.Count).First(i=>i!=selected);seq.SelectedPlayer=other;Require(seq.VisibleKillMarksForChecks==match.Kills.Count(k=>k.Killer==other||k.Victim==other),"Selecting another player updates the event filter");
  seq.AllKillsVisible=true;var iso=match.Players.Single(p=>p.AgentName=="Iso").Index;seq.SelectedPlayer=iso;var isoExpected=match.Kills.Where(k=>k.Killer==iso||k.Victim==iso).ToArray();var isoEvents=seq.SelectedEventsForChecks;
  Require(seq.VisibleKillMarksForChecks==13&&isoEvents.Count(e=>e.Kind=="Kill")==7&&isoEvents.Count(e=>e.Kind=="Death")==6&&seq.MatchEventMarksForChecks==match.Kills.Count&&seq.LaneForChecks("MatchEvents") is not null,"Enabling global events then selecting Iso keeps his 7 kills / 6 deaths in a strict lane and puts all 70 kills in Match events");
  Require(isoEvents.Select(e=>(e.TimeMs,e.Killer,e.Victim)).SequenceEqual(isoExpected.Select(k=>(k.TimeMs,k.Killer,k.Victim)))&&isoEvents.Any(e=>e.Label=="Death: Miks")&&isoEvents.Any(e=>e.Label=="Kill: Jett")&&isoEvents.All(e=>e.Label.StartsWith(e.Kind+": ")&&e.Color==(e.Kind=="Kill"?SequencerTimeline.KillArgb:SequencerTimeline.DeathArgb)),"Iso's selected-perspective labels preserve exact source participants/timing and stable kill/death colors");
  seq.CoverageVisible=true;seq.PlayersExpanded=true;seq.Measure(new Size(1200,1000));Require(seq.LaneForChecks("Coverage") is not null&&Enumerable.Range(0,match.Players.Count).All(i=>seq.LaneForChecks("Player",i) is not null)&&seq.DesiredSize.Height>compact,"Explicit detail toggles reveal coverage and every player's lane");
  seq.CoverageVisible=false;seq.PlayersExpanded=false;seq.AllKillsVisible=false;seq.Measure(new Size(1200,1000));Require(seq.DesiredSize.Height==compact&&seq.LaneForChecks("MatchEvents") is null,"Turning detail tracks off releases their vertical space");
  seq.Arrange(new Rect(0,0,1200,800));seq.UpdateLayout();Require(seq.ActualHeight<=compact,"Without a host height the timeline measures only its tracks");
  seq.MinHeight=420;seq.Measure(new Size(1200,1000));seq.Arrange(new Rect(0,0,1200,420));seq.UpdateLayout();Require(seq.ActualHeight==420,"The studio stretches the timeline to its panel, so the grid and header column run to the bottom instead of stopping under the last track");seq.MinHeight=0;

  var project=CineProject.CreateNew("Lens check",ReplayClip.ExpectedReplaySha256,"");var legacy=JsonNode.Parse(CineProjectStore.Serialize(project))!.AsObject();legacy.Remove("PlayerCameraFov");legacy.Remove("ShotCameraFov");var old=CineProjectStore.Parse(JsonSerializer.SerializeToUtf8Bytes(legacy));
  Require(old.PlayerCameraFov==103&&old.ShotCameraFov==103,"Older projects without lens settings reopen at the original 103-degree defaults");
  project.PlayerCameraFov=81;project.ShotCameraFov=117;var copy=CineProjectStore.Parse(CineProjectStore.Serialize(project));Require(copy.PlayerCameraFov==81&&copy.ShotCameraFov==117,"Independent Player and Shot camera fields of view survive serialization and reopen");
  foreach(var invalid in new[]{9d,151d,double.NaN,double.PositiveInfinity}){copy.PlayerCameraFov=invalid;var rejected=false;try{CineProjectStore.Validate(copy);}catch(InvalidDataException){rejected=true;}Require(rejected,"Invalid Player camera FOV is rejected: "+invalid.ToString(System.Globalization.CultureInfo.InvariantCulture));}
  File.WriteAllText(Path.Combine(root,"studio-layout-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,CompactTimelineHeight=compact,Scope="WPF controls and persistence without creating or showing a Window. Physical drag input, viewport FOV pixels and final studio appearance require separate runtime QA."},new JsonSerializerOptions{WriteIndented=true}));return Task.CompletedTask;
 }
 static IEnumerable<T> FindAll<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in FindAll<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return c;}
}
