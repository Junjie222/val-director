using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.KeyAction;
namespace ValorantMvm;
// --verify-frame-step <new-dir> [cpu]: frame stepping with the camera held.
// CPU: the render-frame grid against VideoFrameRate.FrameTimes (the exact clock a work-area render samples) for whole, rational, high and
// slow-motion rates, before and after the work-area start, at the replay's ends; recorded-sample stepping against the pinned player tracks;
// the four new default bindings (no collision with any existing default, the camera controls unchanged) and an older keybinds.json.
// GPU (without "cpu"): the real studio off-screen with dispatched actions and keys: one frame / one sample per step, the shot camera and
// free pose held (a campath being followed is held at the pose it showed), playback paused first, Player camera stepping, status text,
// Timeline menu items and transport buttons, and a screenshot.
static class FrameStepVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static InputBinding B(string input,bool ctrl=false,bool alt=false,bool shift=false)=>new(input,ctrl,alt,shift);
 public static async Task RunAsync(string root,bool cpuOnly)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Frame step verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   Cpu(root,Require,stats);
   if(!cpuOnly){if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");window=await Studio(root,Require,stats,images);}
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"frame-step-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=cpuOnly?"cpu":"cpu+studio",Failure=failure,BuildSha256=ProjectSession.Hash(typeof(FrameStepVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Steps follow the project frame rate and constant render speed from the work-area start; speed ramps and frozen moments are not followed (a ramp steps at 1x). Recorded samples are the selected player's track rows. Off-screen studio with dispatched actions and keys; physical input on the user's monitor is not exercised."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  // ---- render-frame grid: every distinct time a work-area render samples, in order, both ways
  const long anchor=540601,span=3000,duration=MatchData.ExpectedDurationMs;
  string[] rates=["24","25","30","30000/1001","50","60","120","144","240","1000"];double[] speeds=[1,.5,.25,.1,.01,2,4];var walked=0;var rng=new Random(20261106);
  foreach(var text in rates)foreach(var speed in speeds)
  {
   var rate=VideoFrameRate.Parse(text);var frames=rate.FrameTimes(anchor,anchor+span,speed);var distinct=frames.Distinct().ToArray();var label=$"{text} fps at {ReplaySpeed.Display(speed)}";
   var forward=new List<long>();var t=anchor-1L;
   while(FrameStep.RenderFrame(t,1,rate,speed,anchor,duration) is { } next&&next.TimeMs<anchor+span)
   {
    if(next.TimeMs<=t||Array.IndexOf(frames,next.TimeMs)!=next.Index){Require(false,$"{label}: next frame after {t} is {next.TimeMs} (index {next.Index}), the first render frame at that time");}
    forward.Add(next.TimeMs);t=next.TimeMs;
   }
   Require(forward.SequenceEqual(distinct),$"{label}: Next frame from just before the work-area start visits exactly the {distinct.Length} distinct times a render samples");
   var back=new List<long>();t=distinct[^1];back.Add(t);
   while(FrameStep.RenderFrame(t,-1,rate,speed,anchor,duration) is { } prev&&prev.TimeMs>=anchor){if(prev.TimeMs>=t||Array.IndexOf(frames,prev.TimeMs)!=prev.Index)Require(false,$"{label}: previous frame before {t} is {prev.TimeMs} (index {prev.Index})");back.Add(prev.TimeMs);t=prev.TimeMs;}
   back.Reverse();Require(back.SequenceEqual(distinct),$"{label}: Previous frame walks the same times back to the work-area start");
   for(var i=0;i<40;i++)
   {
    var at=anchor+rng.NextInt64(1,span-1);var n=FrameStep.RenderFrame(at,1,rate,speed,anchor,duration);var p=FrameStep.RenderFrame(at,-1,rate,speed,anchor,duration);
    var en=distinct.FirstOrDefault(x=>x>at,-1);var ep=distinct.LastOrDefault(x=>x<at,-1);
    if(en>=0&&n?.TimeMs!=en||ep>=0&&p?.TimeMs!=ep)Require(false,$"{label}: from {at} next {n?.TimeMs} (want {en}), previous {p?.TimeMs} (want {ep})");
   }
   walked+=distinct.Length;
  }
  Require(true,$"Render-frame steps match VideoFrameRate.FrameTimes for {rates.Length} rates × {speeds.Length} speeds, including 280 random in-between times each ({walked} distinct frame times walked)");
  stats["GridFramesWalked"]=walked;
  // hand-computed values: 60 fps from 460000 (frame 120 = 462000), 29.97 from the Production check's 540601 / 540634 / 540667
  var r60=VideoFrameRate.Parse("60");var ntsc=VideoFrameRate.Parse("30000/1001");
  Require(FrameStep.RenderFrame(462000,1,r60,1,460000,duration)==new FrameStep.Stop(462016,121)&&FrameStep.RenderFrame(462000,-1,r60,1,460000,duration)==new FrameStep.Stop(461983,119)&&FrameStep.RenderFrame(462005,-1,r60,1,460000,duration)==new FrameStep.Stop(462000,120),
   "60 fps from a 460000 ms work-area start: 462000 is frame 120, next 462016 (121), previous 461983 (119); from 462005 back lands on 462000");
  Require(FrameStep.RenderFrame(540601,1,ntsc,1,540601,duration)==new FrameStep.Stop(540634,1)&&FrameStep.RenderFrame(540640,1,ntsc,1,540601,duration)==new FrameStep.Stop(540667,2)&&FrameStep.RenderFrame(540667,-1,ntsc,1,540601,duration)==new FrameStep.Stop(540634,1),
   "30000/1001 keeps its exact rational clock: 540601 → 540634 → 540667 and back");
  Require(FrameStep.RenderFrame(462000,1,r60,.5,460000,duration)==new FrameStep.Stop(462008,241)&&FrameStep.RenderFrame(462000,1,VideoFrameRate.Parse("24"),1,460000,duration)==new FrameStep.Stop(462041,49),"0.5x at 60 fps steps 8 ms (frame 241); 24 fps steps to 462041 (frame 49)");
  // before the work-area start the grid continues backwards; at the replay's ends there is nothing further
  var walk=new List<FrameStep.Stop>();long cur=anchor;for(var i=0;i<60&&FrameStep.RenderFrame(cur,-1,r60,1,anchor,duration) is { } s;i++){walk.Add(s);cur=s.TimeMs;}
  Require(walk.Count==60&&walk.Select((s,i)=>s.Index==-(i+1)).All(x=>x)&&walk.Zip(walk.Skip(1)).All(z=>z.First.TimeMs-z.Second.TimeMs is 16 or 17)&&walk.All(s=>FrameStep.RenderFrame(s.TimeMs,1,r60,1,anchor,duration)?.TimeMs==(s.Index==-1?anchor:walk[(int)(-s.Index-2)].TimeMs)),
   "Before the work-area start the 60 fps grid continues backwards (frames -1 … -60, 16-17 ms apart) and Next returns along the same frames");
  Require(FrameStep.RenderFrame(duration,1,r60,1,460000,duration) is null&&FrameStep.RenderFrame(0,-1,r60,1,460000,duration) is null&&FrameStep.RenderFrame(duration-3,1,r60,1,460000,duration) is var last&&(last is null||last.Value.TimeMs<=duration)&&FrameStep.RenderFrame(5,-1,r60,1,460000,duration) is var first&&(first is null||first.Value.TimeMs>=0),
   "Nothing past the replay's end or before 0: Next at the end and Previous at 0 report no frame, and no step leaves the replay");
  // ---- recorded samples
  int[] synthetic=[100,133,166,200];
  Require(FrameStep.RecordedSample(synthetic,100,1,duration)==new FrameStep.Stop(133,1)&&FrameStep.RecordedSample(synthetic,99,1,duration)==new FrameStep.Stop(100,0)&&FrameStep.RecordedSample(synthetic,133,-1,duration)==new FrameStep.Stop(100,0)
   &&FrameStep.RecordedSample(synthetic,150,-1,duration)==new FrameStep.Stop(133,1)&&FrameStep.RecordedSample(synthetic,100,-1,duration) is null&&FrameStep.RecordedSample(synthetic,200,1,duration) is null&&FrameStep.RecordedSample([],5,1,duration) is null,
   "Recorded samples: next is the first sample after the playhead, previous the last before it; none past the first / last sample or with no samples");
  var match=MatchData.LoadBundled();var player=match.RecordingPlayer>=0?match.RecordingPlayer:0;var times=match.SampleTimes(player);
  var i0=Enumerable.Range(0,times.Count).First(i=>times[i]>462000);var seen=new List<long>();long at2=462000;
  for(var i=0;i<200&&FrameStep.RecordedSample(times,at2,1,match.DurationMs) is { } s;i++){seen.Add(s.TimeMs);at2=s.TimeMs;if(times[(int)s.Index]!=s.TimeMs)Require(false,$"Sample index {s.Index} is not at {s.TimeMs}");}
  var back2=new List<long>();for(var i=0;i<199&&FrameStep.RecordedSample(times,at2,-1,match.DurationMs) is { } s;i++){back2.Add(s.TimeMs);at2=s.TimeMs;}
  Require(seen.SequenceEqual(times.Skip(i0).Take(200).Select(x=>(long)x))&&back2.SequenceEqual(seen.Take(199).Reverse()),$"200 Next sample steps from 462000 ms visit {match.Players[player].Label}'s next 200 recorded track rows in order, and Previous walks them back");
  var gaps=seen.Zip(seen.Skip(1),(a,b)=>b-a).ToArray();stats["SampleSpacingMs"]=new{Player=match.Players[player].Label,Min=gaps.Min(),Max=gaps.Max(),Median=gaps.Order().ElementAt(gaps.Length/2)};
  // ---- keybinds
  Keybinds.StorageFolder=Path.Combine(root,"keybinds");Keybinds.Load();
  Require(Keybinds.Describe(PreviousFrame)=="Shift+Comma"&&Keybinds.Describe(NextFrame)=="Shift+Period"&&Keybinds.Describe(PreviousSample)=="Alt+Comma"&&Keybinds.Describe(NextSample)=="Alt+Period",
   "Defaults: Shift+Comma / Shift+Period step one render frame, Alt+Comma / Alt+Period one recorded sample (beside Comma / Period for 1 s)");
  Require(Keybinds.Validate(Keybinds.Defaults) is null,"The defaults still have no conflicts");
  var newActions=new[]{PreviousFrame,NextFrame,PreviousSample,NextSample};var mine=newActions.SelectMany(a=>Keybinds.Defaults[a]).ToArray();
  var clashes=Keybinds.Defaults.Where(p=>!newActions.Contains(p.Key)).SelectMany(p=>p.Value.Where(mine.Contains).Select(b=>$"{b} on {p.Key}")).ToArray();
  Require(clashes.Length==0,"No new default reuses any other action's default"+(clashes.Length>0?": "+string.Join(", ",clashes):""));
  Require(Keybinds.Fired(Key.OemComma,ModifierKeys.Shift).SequenceEqual([PreviousFrame])&&Keybinds.Fired(Key.OemPeriod,ModifierKeys.Shift).SequenceEqual([NextFrame])&&Keybinds.Fired(Key.OemComma,ModifierKeys.Alt).SequenceEqual([PreviousSample])&&Keybinds.Fired(Key.OemPeriod,ModifierKeys.Alt).SequenceEqual([NextSample])
   &&Keybinds.Fired(Key.OemComma,ModifierKeys.None).SequenceEqual([SeekBack])&&Keybinds.Fired(Key.OemPeriod,ModifierKeys.None).SequenceEqual([SeekForward]),"Each new key fires only its action; Comma / Period alone still seek 1 s");
  Require(Keybinds.FiredMouse(MouseButton.Middle,ModifierKeys.None).SequenceEqual([AddKey])&&Keybinds.FiredMouse(MouseButton.XButton2,ModifierKeys.None).SequenceEqual([PlayPath])&&Keybinds.Describe(MoveUp)=="Space"&&Keybinds.Describe(MoveDown)=="Ctrl"
   &&Keybinds.Describe(RollLeft)=="Z / Q"&&Keybinds.Describe(RollRight)=="C / E"&&Keybinds.Describe(ToggleUi)=="Tab"&&Keybinds.Describe(Stop)=="Backspace","The camera controls are unchanged: Mouse 3 key, Mouse 5 cinematic, Space up, Ctrl down, Z/Q and C/E tilt, Tab fly mode, Backspace stop");
  Require(Keybinds.Groups.Single(g=>g.Name=="Playback").Actions.Intersect(newActions).Count()==4&&Keybinds.Groups.SelectMany(g=>g.Actions).Order().SequenceEqual(Enum.GetValues<KeyAction>())&&newActions.All(a=>!Keybinds.IsHoldAction(a)&&!string.IsNullOrEmpty(Keybinds.Detail(a)))&&Enum.GetValues<KeyAction>().Select(Keybinds.Label).Distinct().Count()==Enum.GetValues<KeyAction>().Length,
   "The four actions are rebindable commands in the Playback group of Controls & keybinds, each with its own label and a description");
  var old=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"SeekBack\":[{\"input\":\"OemComma\"}]}}"));
  Require(old.Notes.Length==0&&old.Map[PreviousFrame].SequenceEqual([B("OemComma",shift:true)])&&old.Map[NextSample].SequenceEqual([B("OemPeriod",alt:true)]),"An older keybinds.json without these actions gets their defaults");
  var taken=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Info\":[{\"input\":\"OemPeriod\",\"shift\":true}]}}"));
  Require(taken.Map[NextFrame].Count==0&&taken.Map[Info].SequenceEqual([B("OemPeriod",shift:true)])&&taken.Notes.Any(n=>n.StartsWith(Keybinds.Label(NextFrame),StringComparison.Ordinal)&&n.Contains("Shift+Period",StringComparison.Ordinal)),"A file that already uses Shift+Period keeps it; Next frame is left unbound and the load note says why");
  Keybinds.StorageFolder=null;
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Frame step check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var match=w.MatchForChecks;var duration=match.DurationMs;string Clock(long ms)=>TimelineInk.Clock(ms);
   RenderSettings.CustomFrameRate="60";RenderSettings.Speed=1;RenderSettings.TimeCurve=null;RenderSettings.Freezes=null;w.Timeline.SetWorkArea(new ReplayWorkArea(460000,470000),true);
   var grid=VideoFrameRate.Parse("60").FrameTimes(460000,470000);long Next(long t)=>grid.First(x=>x>t);long Prev(long t)=>grid.Last(x=>x<t);
   // ---- menu and transport
   var timeline=Find<Menu>(w).First().Items.OfType<MenuItem>().Single(m=>(m.Header as string)=="Timeline");
   var expected=new (string Header,KeyAction Action)[]{("Previous frame",PreviousFrame),("Next frame",NextFrame),("Previous recorded sample",PreviousSample),("Next recorded sample",NextSample)};
   Require(expected.All(e=>timeline.Items.OfType<MenuItem>().Any(m=>(m.Header as string)==e.Header&&m.InputGestureText==Keybinds.Describe(e.Action))),"The Timeline menu lists Previous / Next frame and Previous / Next recorded sample with their current keys");
   var buttons=Find<Button>(w).ToArray();var back=buttons.SingleOrDefault(b=>b.Name=="FrameBack");var forward=buttons.SingleOrDefault(b=>b.Name=="FrameForward");
   Require(back is not null&&forward is not null&&(back.ToolTip as string ?? "").Contains(Keybinds.Describe(PreviousFrame),StringComparison.Ordinal)&&(forward.ToolTip as string ?? "").Contains(Keybinds.Describe(NextFrame),StringComparison.Ordinal),"The transport has previous / next frame buttons whose tooltips name their keys");
   // ---- free shot camera: one frame each way, camera untouched
   w.SelectTab(0);w.SelectPlayer(match.RecordingPlayer>=0?match.RecordingPlayer:0);var pose=new CameraPose(1200,-800,350,35,-8,0,80);w.SetFreePoseForChecks(pose);w.SeekTo(462000);
   w.Dispatch(NextFrame);Require(w.TimeMs==462016&&w.TimeMs==Next(462000)&&w.FreePose==pose&&w.Current?.Camera==pose&&!w.IsPlaying,"Next frame at 60 fps moves the playhead from 462000 to 462016 ms and the free shot camera stays exactly where it was");
   Require(w.StatusText.StartsWith(Clock(462016),StringComparison.Ordinal)&&w.StatusText.Contains("60 fps",StringComparison.Ordinal)&&w.StatusText.Contains("camera held",StringComparison.Ordinal),$"The status bar shows the time reached, the rate and that the camera is held: \"{w.StatusText}\"");
   stats["StatusFrame"]=w.StatusText;
   w.Dispatch(PreviousFrame);w.Dispatch(PreviousFrame);Require(w.TimeMs==Prev(462000)&&w.FreePose==pose,"Previous frame twice goes back to 461983 ms (one frame before 462000), camera unchanged");
   w.SeekTo(462005);w.Dispatch(PreviousFrame);Require(w.TimeMs==462000,"From between frames Previous frame lands on the frame just before the playhead");
   Keyboard.ClearFocus();w.SeekTo(462000);Require(w.KeyDownForChecks(Key.OemPeriod,ModifierKeys.Shift)&&w.TimeMs==462016&&w.KeyDownForChecks(Key.OemComma,ModifierKeys.Shift)&&w.TimeMs==462000&&w.FreePose==pose,"Shift+Period / Shift+Comma through the studio's key handler step one frame each way");
   Require(w.KeyDownForChecks(Key.OemComma,ModifierKeys.None)&&w.TimeMs==461000,"Comma alone still seeks back 1 s");
   // ---- while playing: pauses first, then steps from where it paused
   w.SeekTo(463000);w.TogglePlay();await Task.Delay(400);Require(w.IsPlaying,"Playback runs");var paused=w.TimeMs;w.Dispatch(NextFrame);
   Require(!w.IsPlaying&&w.TimeMs==Next(paused)&&w.FreePose==pose,$"Next frame while playing pauses first, then steps one frame from where it paused ({paused} → {w.TimeMs} ms)");
   await Task.Delay(250);Require(!w.IsPlaying&&w.TimeMs==Next(paused),"It stays paused on that frame");
   // ---- a campath being followed is held at the pose it showed
   w.SetFreePoseForChecks(pose);w.SeekTo(462000);w.AddKey();var poseB=new CameraPose(1800,-300,420,80,-2,0,70);w.SetFreePoseForChecks(poseB);w.SeekTo(466000);w.AddKey();
   w.Dispatch(ResetToPath);w.SeekTo(464000);var shown=w.Current!.Camera;
   Require(w.FollowPath&&w.Editor.PathPose(464000)==shown&&w.Editor.PathPose(Next(464000))!=shown&&shown!=poseB,"The camera follows the campath and the path pose would change by the next frame");
   w.Dispatch(NextFrame);Require(w.TimeMs==Next(464000)&&!w.FollowPath&&w.FreePose==shown&&w.Current!.Camera==shown,"Next frame while following the campath holds the shot camera at the pose it showed (it becomes the free camera)");
   w.PlayCinematic();await Task.Delay(400);Require(w.IsPlaying&&w.FollowPath,"Play cinematic runs");var t0=w.TimeMs;var pathPose=w.Editor.PathPose(t0);w.Dispatch(PreviousFrame);
   Require(!w.IsPlaying&&w.TimeMs==Prev(t0)&&!w.FollowPath&&w.FreePose==pathPose&&w.Current!.Camera==pathPose,$"Previous frame during Play cinematic pauses and holds the camera where the cinematic had it ({t0} → {w.TimeMs} ms)");
   w.Dispatch(KeyAction.Stop);
   // ---- slow motion and the ends of the replay
   RenderSettings.Speed=.5;w.SeekTo(462000);w.Dispatch(NextFrame);var slow=VideoFrameRate.Parse("60").FrameTimes(460000,470000,.5).First(x=>x>462000);
   Require(w.TimeMs==slow&&slow==462008&&w.StatusText.Contains("0.5x",StringComparison.Ordinal),"At 0.5x render speed one frame is 8 ms of replay (the frames a slow-motion render samples) and the status says 0.5x");RenderSettings.Speed=1;
   w.SeekTo(0);w.Dispatch(PreviousFrame);Require(w.TimeMs==0&&w.StatusText.Contains("No earlier frame",StringComparison.Ordinal),"Previous frame at 0 stays put and says so");
   w.SeekTo(duration);w.Dispatch(NextFrame);Require(w.TimeMs==duration&&w.StatusText.Contains("No later frame",StringComparison.Ordinal),"Next frame at the end stays put and says so");
   // ---- recorded samples
   var p=w.SelectedPlayer;var samples=match.SampleTimes(p);var heldPose=w.FreePose;w.SeekTo(462000);w.Dispatch(NextSample);var s1=samples.First(x=>x>462000);
   Require(w.TimeMs==s1&&w.FreePose==heldPose&&w.StatusText.StartsWith(Clock(s1),StringComparison.Ordinal)&&w.StatusText.Contains("recorded sample",StringComparison.Ordinal),$"Next recorded sample goes to {match.Players[p].Label}'s next track row ({s1} ms), camera held: \"{w.StatusText}\"");
   stats["StatusSample"]=w.StatusText;
   w.Dispatch(NextSample);var s2=samples.First(x=>x>s1);w.Dispatch(PreviousSample);Require(w.TimeMs==s1&&s2>s1,"Next then Previous recorded sample return to the same row");
   Require(w.KeyDownForChecks(Key.OemPeriod,ModifierKeys.Alt)&&w.TimeMs==s2&&w.KeyDownForChecks(Key.OemComma,ModifierKeys.Alt)&&w.TimeMs==s1,"Alt+Period / Alt+Comma through the key handler step one recorded sample");
   // ---- Player camera: the recorded view plays, the free camera is untouched
   w.SelectTab(1);var free=w.FreePose;w.SeekTo(462000);w.Dispatch(NextFrame);Require(w.Tab==1&&w.TimeMs==462016&&w.FreePose==free&&w.StatusText.StartsWith(Clock(462016),StringComparison.Ordinal),"In the Player camera Next frame steps the playhead and leaves the free camera alone");
   w.Dispatch(NextSample);Require(w.TimeMs==samples.First(x=>x>462016),"Next recorded sample works in the Player camera");
   w.SelectTab(0);w.SeekTo(462000);w.Dispatch(NextFrame);w.Refresh();
   var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);
   var png=Path.Combine(root,"studio-frame-step.png");await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),"Screenshot of the studio after a frame step");
   Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
