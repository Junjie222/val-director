using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.KeyAction;
namespace ValorantMvm;
// --verify-replace-key <new-dir> [cpu]: key reuse without losing your place.
// CPU: CinematicShotEditor.ReplaceKey (the selected key takes a view at its own time, keeps its ID and cut, one undo step, refused for an
// unknown key or an invalid pose, no step when nothing changes); the two new default bindings (no collision with any default or with the
// studio's fixed shortcuts, the camera controls unchanged, an older keybinds.json); the timeline's single click (select only) and
// double-click on a key (go to it) next to double-click on an empty keys row (fit).
// Studio (without "cpu"): the real studio off-screen: a click in the Keys list or on the timeline selects without seeking, double-click
// and Go to key still seek, Replace selected key and Apply key view here from the binding, its key, the Keys list / timeline context
// menu and the Edit menu, in both camera tabs, undo / redo, Page Up / Page Down unchanged, and a screenshot.
static class ReplaceKeyVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static InputBinding B(string input,bool ctrl=false,bool alt=false,bool shift=false)=>new(input,ctrl,alt,shift);
 static CameraPose Pose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
 static string Json(object o)=>JsonSerializer.Serialize(o);
 static MouseButtonEventArgs Button(MouseButton b,RoutedEvent ev,int clicks)
 {
  var a=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,b){RoutedEvent=ev};
  typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.GetSetMethod(true)!.Invoke(a,[clicks]);return a;
 }
 public static async Task RunAsync(string root,bool cpuOnly)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Replace key verification output must be new.");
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
   File.WriteAllText(Path.Combine(root,"replace-key-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=cpuOnly?"cpu":"cpu+studio",Failure=failure,BuildSha256=ProjectSession.Hash(typeof(ReplaceKeyVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Off-screen studio with dispatched actions, keys and synthesised routed mouse events (double-click via the internal ClickCount setter); physical input on the user's monitor is not exercised. The replaced key keeps its time, ID and cut; per-key tangents do not exist in this editor."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  // ---- editor: replace one key by its ID
  const string demo=ReplayClip.ExpectedReplaySha256;
  CameraKey K(long t,CameraPose p,bool cut=false)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=t,X=p.X,Y=p.Y,Z=p.Z,Yaw=p.Yaw,Pitch=p.Pitch,Roll=p.Roll,Fov=p.Fov,Cut=cut};
  var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,3,75);var p3=new CameraPose(1800,-300,420,80,-2,0,70);var fresh=new CameraPose(-2500,4100,900,-120,12,-6,62);
  var shot=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Camera 1",DemoId=demo,Keys=[K(10000,p1),K(20000,p2,true),K(30000,p3)],Interpolation=CameraInterpolation.Linear};
  var shots=new List<CameraShot>{shot};var ed=new CinematicShotEditor(shots,demo,1_000_000,_=>throw new InvalidOperationException("No world in the CPU check."));
  var ids=ed.Active.Keys.Select(k=>k.Id).ToArray();var before=Json(ed.Shots);var depth=ed.UndoDepth;var edits=ed.Edits;var changes=0;ed.Changed+=()=>changes++;
  var replaced=ed.ReplaceKey(ids[1],fresh);var keys=ed.Active.Keys;
  Require(replaced&&keys.Count==3&&keys[1].Id==ids[1]&&keys[1].TimeMs==20000&&Pose(keys[1])==fresh&&keys[1].Cut,"ReplaceKey writes the view into key 2 at its own time (20 s); its ID and its hard cut stay");
  Require(Pose(keys[0])==p1&&Pose(keys[2])==p3&&keys[0].TimeMs==10000&&keys[2].TimeMs==30000&&keys.Select(k=>k.Id).SequenceEqual(ids),"The other keys, their times and the key order are untouched");
  Require(ed.UndoDepth==depth+1&&ed.Edits==edits+1&&changes==1&&ed.LastKeyId==ids[1]&&ed.LastMessage.Contains("replaced",StringComparison.Ordinal),$"It is one undo step with one change notice; LastKeyId names the key: \"{ed.LastMessage}\"");
  var after=Json(ed.Shots);ed.Undo();Require(Json(ed.Shots)==before,"Undo restores the key's old view exactly");ed.Redo();Require(Json(ed.Shots)==after,"Redo puts the new view back");
  depth=ed.UndoDepth;Require(!ed.ReplaceKey(ids[1],fresh)&&ed.UndoDepth==depth&&Json(ed.Shots)==after&&ed.LastMessage.Contains("already",StringComparison.Ordinal),$"The same view again changes nothing and adds no undo step: \"{ed.LastMessage}\"");
  Require(!ed.ReplaceKey(Guid.NewGuid().ToString("D"),p1)&&ed.UndoDepth==depth&&Json(ed.Shots)==after&&ed.LastMessage.Length>0,$"An unknown key is refused without an edit: \"{ed.LastMessage}\"");
  var threw=false;try{ed.ReplaceKey(ids[0],p1 with{Fov=0});}catch(InvalidDataException){threw=true;}
  Require(threw&&ed.UndoDepth==depth&&Json(ed.Shots)==after,"An invalid view (FOV 0) throws and leaves the keys alone");
  var other=ed.NewShot("Other");ed.Capture(5000,p1);var otherKey=ed.LastKeyId!;var otherDepth=ed.UndoDepth;
  Require(!ed.ReplaceKey(ids[0],fresh)&&ed.UndoDepth==otherDepth,"A key of another (inactive) camera is not found in the active one");
  ed.Select(shot.Id);Require(ed.ReplaceKey(ids[0],fresh)&&Pose(ed.Shots.Single(s=>s.Id==other.Id).Keys.Single(k=>k.Id==otherKey))==p1,"Replacing in the active camera leaves the other camera's keys alone");
  // ---- keybinds
  Keybinds.StorageFolder=Path.Combine(root,"keybinds");Keybinds.Load();
  Require(Keybinds.Describe(ReplaceKey)=="U"&&Keybinds.Describe(ApplyKeyView)=="T","Defaults: U replaces the selected key with the current view, T applies the selected key's view here");
  Require(Keybinds.Validate(Keybinds.Defaults) is null,"The defaults still have no conflicts");
  var newActions=new[]{ReplaceKey,ApplyKeyView};var mine=newActions.SelectMany(a=>Keybinds.Defaults[a]).ToArray();
  var clashes=Keybinds.Defaults.Where(p=>!newActions.Contains(p.Key)).SelectMany(p=>p.Value.Where(b=>mine.Any(m=>m.Input==b.Input)).Select(b=>$"{b} on {p.Key}")).ToArray();
  Require(clashes.Length==0,"No other default uses U or T with any modifier"+(clashes.Length>0?": "+string.Join(", ",clashes):""));
  // the studio's fixed shortcuts outside the keybinds table: G / R object move / rotate, Ctrl+C / Ctrl+V scene keys, F9 eases, Ctrl+Alt+H, Space, Delete
  InputBinding[] fixedKeys=[B("G"),B("R"),B("C",ctrl:true),B("V",ctrl:true),B("F9"),B("F9",shift:true),B("F9",ctrl:true,shift:true),B("H",ctrl:true,alt:true),B("Space"),B("Delete")];
  Require(!mine.Any(fixedKeys.Contains),"Neither default is one of the studio's fixed shortcuts (G / R object tools, Ctrl+C / Ctrl+V and F9 scene keys, Space, Delete)");
  Require(Keybinds.Fired(Key.U,ModifierKeys.None).SequenceEqual([ReplaceKey])&&Keybinds.Fired(Key.T,ModifierKeys.None).SequenceEqual([ApplyKeyView])&&Keybinds.Fired(Key.U,ModifierKeys.None,true).SequenceEqual([ReplaceKey])&&Keybinds.Fired(Key.T,ModifierKeys.None,true).SequenceEqual([ApplyKeyView]),
   "U and T each fire only their action, also while flying (right mouse held), so a reframed view can be written straight back");
  Require(Keybinds.FiredMouse(MouseButton.Middle,ModifierKeys.None).SequenceEqual([AddKey])&&Keybinds.Describe(AddKey)=="Mouse 3 / K"&&Keybinds.FiredMouse(MouseButton.XButton2,ModifierKeys.None).SequenceEqual([PlayPath])&&Keybinds.Describe(MoveUp)=="Space"&&Keybinds.Describe(MoveDown)=="Ctrl"
   &&Keybinds.Describe(RollLeft)=="Z / Q"&&Keybinds.Describe(RollRight)=="C / E"&&Keybinds.Describe(ToggleUi)=="Tab"&&Keybinds.Describe(Stop)=="Backspace"&&Keybinds.Describe(PreviousKey)=="Page Up"&&Keybinds.Describe(NextKey)=="Page Down",
   "The camera controls are unchanged: Mouse 3 / K key, Mouse 5 cinematic, Space up, Ctrl down, Z/Q and C/E tilt, Tab fly mode, Backspace stop, Page Up / Page Down keys");
  Require(Keybinds.Groups.Single(g=>g.Name=="Camera keys").Actions.Intersect(newActions).Count()==2&&Keybinds.Groups.SelectMany(g=>g.Actions).Order().SequenceEqual(Enum.GetValues<KeyAction>())&&newActions.All(a=>!Keybinds.IsHoldAction(a)&&!string.IsNullOrEmpty(Keybinds.Detail(a)))&&Enum.GetValues<KeyAction>().Select(Keybinds.Label).Distinct().Count()==Enum.GetValues<KeyAction>().Length,
   "Both actions are rebindable commands in the Cameras group of Controls & keybinds, each with its own label and a description");
  var old=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"AddKey\":[{\"input\":\"MiddleMouse\"}]}}"));
  Require(old.Notes.Length==0&&old.Map[ReplaceKey].SequenceEqual([B("U")])&&old.Map[ApplyKeyView].SequenceEqual([B("T")]),"An older keybinds.json without these actions gets their defaults");
  var taken=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Info\":[{\"input\":\"U\"}]}}"));
  Require(taken.Map[ReplaceKey].Count==0&&taken.Map[Info].SequenceEqual([B("U")])&&taken.Notes.Any(n=>n.StartsWith(Keybinds.Label(ReplaceKey),StringComparison.Ordinal)&&n.Contains('U')),"A file that already uses U keeps it; Replace selected key is left unbound and the load note says why");
  Keybinds.StorageFolder=null;
  // ---- timeline: click selects, double-click on a key goes to it, double-click on an empty keys row still fits
  var log=new List<string>();var seq=new SequencerTimeline();seq.KeyClicked+=i=>log.Add($"KeyClicked:{i}");seq.KeyDoubleClicked+=i=>log.Add($"KeyDoubleClicked:{i}");seq.Scrub+=ms=>log.Add($"Scrub:{ms}");seq.KeyMoved+=(i,ms)=>log.Add($"KeyMoved:{i}");
  long[] times=[459000,461500,463000,465200,467000,469500];var tk=times.Select(t=>K(t,p1)).ToList();
  seq.SetRange(0,1016006,true);seq.SetKeys(tk,"Shot camera",-1);seq.Fit(456000,472000);TimelineVerification.Lay(seq,1600);
  var lane=seq.LaneForChecks("Keys")??throw new InvalidOperationException("No keys lane");var y=lane.Top+lane.Height/2;var view=(seq.ViewStart,seq.ViewEnd);
  seq.ClickForChecks(new Point(seq.XForChecks(463000)+2,y));Require(log.SequenceEqual(["KeyClicked:2"])&&(seq.ViewStart,seq.ViewEnd)==view,"A single click on a key raises KeyClicked only (no Scrub, no view change)");
  log.Clear();seq.ClickForChecks(new Point(seq.XForChecks(463000)+2,y),2);Require(log.SequenceEqual(["KeyDoubleClicked:2"])&&(seq.ViewStart,seq.ViewEnd)==view,$"The second click of a double-click on a key raises KeyDoubleClicked and does not fit the view ({string.Join(",",log)})");
  log.Clear();seq.ClickForChecks(new Point(seq.XForChecks(471000),y),2);var fit=seq.FitViewForChecks(459000,469500);
  Require(log.Count==0&&Math.Abs(seq.ViewStart-fit.Start)<1e-6&&Math.Abs(seq.ViewEnd-fit.End)<1e-6,"Double-click on an empty part of the keys row still fits the keys");
  Require((seq.HoverForChecks(new Point(seq.XForChecks(463000),y))??"").Contains("double-click",StringComparison.OrdinalIgnoreCase),"The key's hover card says click selects and double-click goes to it");
  stats["KeyHover"]=seq.HoverForChecks(new Point(seq.XForChecks(463000),y));
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Replace key check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var match=w.MatchForChecks;var ed=w.Editor;ContextMenu? captured=null;w.ContextMenuForChecks=m=>captured=m;
   w.SelectTab(0);w.SelectPlayer(match.RecordingPlayer>=0?match.RecordingPlayer:0);
   var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,0,75);var p3=new CameraPose(1800,-300,420,80,-2,0,70);
   w.SetFreePoseForChecks(p1);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(p2);w.SeekTo(464000);w.AddKey();w.SetFreePoseForChecks(p3);w.SeekTo(466000);w.AddKey();
   Require(ed.Active.Keys.Select(k=>k.TimeMs).SequenceEqual([462000L,464000,466000]),"Three keys at 462, 464 and 466 s");
   var ids=ed.Active.Keys.Select(k=>k.Id).ToArray();CameraPose KeyPose(int i)=>Pose(ed.Active.Keys[i]);string Keys()=>Json(ed.Active.Keys);
   UIElement Row(int i)=>(UIElement)w.KeyRowsForChecks.Children[i];
   void RowClick(int i,int clicks=1){var r=Row(i);r.RaiseEvent(Button(MouseButton.Left,UIElement.MouseLeftButtonDownEvent,clicks));r.RaiseEvent(Button(MouseButton.Left,UIElement.MouseLeftButtonUpEvent,clicks));}
   // ---- (b) a click selects without seeking; double-click / Go to key seek
   var free=new CameraPose(2000,-100,500,10,0,0,90);w.SetFreePoseForChecks(free);w.SeekTo(470000);
   RowClick(0);Require(w.SelectedKeyIndex==0&&w.TimeMs==470000&&w.FreePose==free&&w.Current?.Camera==free&&w.Tab==0,"A click on key 1 in the Keys list selects it; the playhead stays at 470 s and the camera does not move");
   Require(w.StatusText.Contains("Key 1",StringComparison.Ordinal)&&w.StatusText.Contains("selected",StringComparison.Ordinal),$"The status bar says which key is selected: \"{w.StatusText}\"");stats["StatusSelect"]=w.StatusText;
   Require(((Row(0) as FrameworkElement)?.ToolTip as string ?? "").Contains("double-click",StringComparison.OrdinalIgnoreCase),"The Keys list row tooltip says click selects and double-click goes to the key");
   var lane=w.Timeline.LaneForChecks("Keys")??throw new InvalidOperationException("No keys lane");var ky=lane.Top+lane.Height/2;
   Point At(long ms){w.Timeline.Fit(460000,468000);return new(w.Timeline.XForChecks(ms),ky);}
   w.Timeline.ClickForChecks(At(464000));Require(w.SelectedKeyIndex==1&&w.TimeMs==470000&&w.FreePose==free,"A click on key 2 on the timeline selects it without seeking or moving the camera");
   w.Timeline.ClickForChecks(At(464000),2);Require(w.SelectedKeyIndex==1&&w.TimeMs==464000&&w.FreePose==p2,"Double-click on the timeline key goes to it: playhead 464 s, camera at the key's view");
   w.SetFreePoseForChecks(free);w.SeekTo(470000);RowClick(2);RowClick(2,2);Require(w.SelectedKeyIndex==2&&w.TimeMs==466000&&w.FreePose==p3,"Double-click on key 3 in the Keys list goes to it");
   w.SetFreePoseForChecks(free);w.SeekTo(470000);w.TogglePlay();await Task.Delay(300);var playing=w.TimeMs;RowClick(0);await Task.Delay(150);
   Require(w.IsPlaying&&w.SelectedKeyIndex==0&&w.TimeMs>=playing,$"While playing, a click selects key 1 and playback carries on from {playing} ms instead of jumping to 462 s ({w.TimeMs} ms)");w.StopPlayback();
   // Page Up / Page Down keep seeking to the previous / next key
   w.SeekTo(463000);w.Dispatch(NextKey);Require(w.TimeMs==464000&&w.FreePose==p2&&w.SelectedKeyIndex==1,"Next key (Page Down) still seeks to the next key and shows its view");
   Keyboard.ClearFocus();Require(w.KeyDownForChecks(Key.PageUp,ModifierKeys.None)&&w.TimeMs==462000&&w.FreePose==p1&&w.SelectedKeyIndex==0,"Page Up through the key handler still seeks to the previous key");
   // ---- (a) replace the selected key with the current view, at the key's own time
   var reframe=new CameraPose(1260,-760,330,41,-11,4,68);w.SetFreePoseForChecks(reframe);w.SeekTo(475000);RowClick(0);var depth=ed.UndoDepth;var before=Keys();
   w.Dispatch(ReplaceKey);
   Require(KeyPose(0)==reframe&&ed.Active.Keys[0].TimeMs==462000&&ed.Active.Keys[0].Id==ids[0]&&KeyPose(1)==p2&&KeyPose(2)==p3&&ed.Active.Keys.Count==3,"Replace selected key writes the current view into key 1 at its own time (462 s); key 1 keeps its ID, keys 2 and 3 are untouched");
   Require(w.TimeMs==475000&&w.FreePose==reframe&&w.SelectedKeyIndex==0&&ed.UndoDepth==depth+1,"The playhead stays at 475 s, the camera stays put, key 1 stays selected, and it is one undo step");
   Require(w.StatusText.Contains("Key 1",StringComparison.Ordinal)&&w.StatusText.Contains("replaced",StringComparison.Ordinal),$"Status: \"{w.StatusText}\"");stats["StatusReplace"]=w.StatusText;var replacedKeys=Keys();
   w.Dispatch(Undo);Require(Keys()==before&&KeyPose(0)==p1,"Undo puts key 1's old view back");w.Dispatch(Redo);Require(Keys()==replacedKeys,"Redo replaces it again");
   var reframe2=reframe with{Z=360,Yaw=47};w.SetFreePoseForChecks(reframe2);depth=ed.UndoDepth;Keyboard.ClearFocus();
   Require(w.KeyDownForChecks(Key.U,ModifierKeys.None)&&KeyPose(0)==reframe2&&ed.Active.Keys[0].TimeMs==462000&&ed.UndoDepth==depth+1,"U through the studio's key handler replaces the selected key");
   depth=ed.UndoDepth;w.Dispatch(ReplaceKey);Require(ed.UndoDepth==depth&&KeyPose(0)==reframe2,"Replacing with the same view adds no undo step");
   // nothing selected: a new campath has no keys
   var first=ed.Active.Id;ed.NewShot("Empty");depth=ed.UndoDepth;Require(w.SelectedKeyIndex<0,"A new camera has no selected key");
   w.Dispatch(ReplaceKey);Require(ed.UndoDepth==depth&&w.StatusText.Contains("Select a key",StringComparison.Ordinal),$"Replace with nothing selected changes nothing and says to select a key: \"{w.StatusText}\"");
   w.Dispatch(ApplyKeyView);Require(w.FreePose==reframe2&&w.StatusText.Contains("Select a key",StringComparison.Ordinal),"Apply key view with nothing selected leaves the camera alone and says to select a key");
   ed.Select(first);Require(ed.Active.Keys.Select(k=>k.Id).SequenceEqual(ids),"Back on the first camera");
   // Player camera: the recorded view is taken over (as Add key does), then written into the selected key
   w.SeekTo(478000);w.SelectTab(1);await Task.Delay(50);RowClick(1);Require(w.Tab==1&&w.SelectedKeyIndex==1&&w.TimeMs==478000,"A click in the Keys list selects key 2 and stays in the Player camera");
   var recorded=w.Current!.Camera;w.Dispatch(ReplaceKey);var k2=ed.Active.Keys[1];
   Require(w.Tab==0&&k2.TimeMs==464000&&k2.Id==ids[1]&&Math.Abs(k2.X-recorded.X)<1e-6&&Math.Abs(k2.Y-recorded.Y)<1e-6&&Math.Abs(k2.Z-recorded.Z)<1e-6&&Math.Abs(k2.Yaw-recorded.Yaw)<1e-6&&Math.Abs(k2.Pitch-recorded.Pitch)<1e-6&&k2.Roll==0&&Pose(k2)==w.FreePose&&w.TimeMs==478000,
    "In the Player camera Replace selected key takes the recorded view over into the Shot camera and writes it into key 2 at 464 s; the playhead stays at 478 s");
   w.Dispatch(Undo);Require(KeyPose(1)==p2,"Undo restores key 2");
   // ---- (c) apply a key's view here: camera only, no seek, no edit
   var elsewhere=new CameraPose(-500,900,600,-30,5,0,95);w.SetFreePoseForChecks(elsewhere);w.SeekTo(480000);RowClick(2);depth=ed.UndoDepth;before=Keys();
   w.Dispatch(ApplyKeyView);
   Require(w.FreePose==p3&&w.Current?.Camera==p3&&w.TimeMs==480000&&Keys()==before&&ed.UndoDepth==depth&&!w.FollowPath&&w.SelectedKeyIndex==2,"Apply key view here puts the camera at key 3's view at 480 s: no seek, no key change, no undo step");
   Require(w.StatusText.Contains("Key 3",StringComparison.Ordinal),$"Status: \"{w.StatusText}\"");stats["StatusApply"]=w.StatusText;
   w.SetFreePoseForChecks(elsewhere);Keyboard.ClearFocus();Require(w.KeyDownForChecks(Key.T,ModifierKeys.None)&&w.FreePose==p3&&w.TimeMs==480000,"T through the key handler applies the selected key's view");
   w.SelectTab(1);w.Dispatch(ApplyKeyView);Require(w.Tab==0&&w.FreePose==p3&&w.TimeMs==480000,"From the Player camera, Apply key view switches to the Shot camera at the key's view, playhead unchanged");
   w.Dispatch(ResetToPath);Require(w.FollowPath,"The camera follows the camera");w.Dispatch(ApplyKeyView);Require(!w.FollowPath&&w.FreePose==p3&&w.Current?.Camera==p3,"Apply key view while following the camera takes the camera off the path, at the key's view");
   // the polishing loop: apply a key's view, reframe, write it back
   RowClick(1);w.Dispatch(ApplyKeyView);var nudged=w.FreePose with{X=w.FreePose.X+25,Pitch=w.FreePose.Pitch-2};w.SetFreePoseForChecks(nudged);w.Dispatch(ReplaceKey);
   Require(KeyPose(1)==nudged&&ed.Active.Keys[1].TimeMs==464000&&w.TimeMs==480000,"Apply key 2's view, nudge it, Replace: key 2 gets the nudged view at 464 s while the playhead never left 480 s");
   // ---- context menus (timeline and Keys list share the key menu) and the Edit menu
   MenuItem Item(ContextMenu m,string prefix)=>m.Items.OfType<MenuItem>().Single(x=>(x.Header as string ?? "").StartsWith(prefix,StringComparison.Ordinal));
   void Invoke(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
   captured=null;Require(w.Timeline.RightClickForChecks(At(466000))&&captured is not null,"Right-click on key 3 on the timeline opens the key menu");
   var menu=captured!;var headers=menu.Items.OfType<MenuItem>().Select(m=>m.Header as string ?? "").ToArray();stats["KeyMenu"]=headers;
   Require(headers.Length==5&&headers[0]=="Go to key 3"&&Item(menu,"Replace with current view").InputGestureText==Keybinds.Describe(ReplaceKey)&&Item(menu,"Apply key view here").InputGestureText==Keybinds.Describe(ApplyKeyView)&&headers[3]=="Copy key"&&headers[4]=="Delete key",
    $"The key menu offers Go to key 3, Replace with current view ({Keybinds.Describe(ReplaceKey)}), Apply key view here ({Keybinds.Describe(ApplyKeyView)}), Copy key and Delete key: {string.Join(" | ",headers)}");
   w.SetFreePoseForChecks(elsewhere);Invoke(Item(menu,"Apply key view here"));Require(w.FreePose==p3&&w.TimeMs==480000&&w.SelectedKeyIndex==2,"Apply key view here from the timeline menu");
   var fromMenu=new CameraPose(1700,-350,440,85,-4,0,72);w.SetFreePoseForChecks(fromMenu);depth=ed.UndoDepth;Invoke(Item(menu,"Replace with current view"));
   Require(KeyPose(2)==fromMenu&&ed.Active.Keys[2].TimeMs==466000&&ed.UndoDepth==depth+1&&w.TimeMs==480000,"Replace with current view from the timeline menu writes key 3 at 466 s");
   captured=null;Row(0).RaiseEvent(Button(MouseButton.Right,UIElement.MouseRightButtonUpEvent,1));Require(captured is not null&&(captured.Items.OfType<MenuItem>().First().Header as string)=="Go to key 1","Right-click on key 1 in the Keys list opens the same key menu");
   Invoke(Item(captured!,"Go to key"));Require(w.TimeMs==462000&&w.FreePose==KeyPose(0),"Go to key still seeks to the key and shows its view");
   var edit=Find<Menu>(w).First().Items.OfType<MenuItem>().Single(m=>(m.Header as string)=="Edit");
   var editReplace=edit.Items.OfType<MenuItem>().SingleOrDefault(m=>(m.Header as string)=="Replace selected key with current view");var editApply=edit.Items.OfType<MenuItem>().SingleOrDefault(m=>(m.Header as string)=="Apply selected key's view here");
   Require(editReplace?.InputGestureText==Keybinds.Describe(ReplaceKey)&&editApply?.InputGestureText==Keybinds.Describe(ApplyKeyView),"The Edit menu lists Replace selected key with current view and Apply selected key's view here with their keys");
   RowClick(1);w.SetFreePoseForChecks(elsewhere);w.SeekTo(481000);Invoke(editApply!);Require(w.FreePose==KeyPose(1)&&w.TimeMs==481000,"Edit › Apply selected key's view here");
   w.SetFreePoseForChecks(fromMenu with{Z=470});Invoke(editReplace!);Require(KeyPose(1)==fromMenu with{Z=470}&&ed.Active.Keys[1].TimeMs==464000&&w.TimeMs==481000,"Edit › Replace selected key with current view");
   // ---- screenshot
   RowClick(1);w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);
   var png=Path.Combine(root,"studio-replace-key.png");await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),"Screenshot of the studio with key 2 selected after a replace");
   Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
