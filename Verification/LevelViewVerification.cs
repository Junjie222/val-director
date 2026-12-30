using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.KeyAction;
namespace ValorantMvm;
// --verify-level-view <new-dir> [cpu]: the Level view action (roll 0 and the project's default lens on the live camera only).
// CPU: CameraLevel.Of (position, yaw and pitch kept, roll 0, FOV the project default, idempotent, a valid pose); the new default binding
// (R is taken by the studio's fixed object-rotate shortcut, so X, between the Z / C tilt keys: no collision with any default or fixed
// shortcut, fires mid-flight, the camera controls unchanged, an older keybinds.json).
// Studio (without "cpu"): the real studio off-screen: the action from its binding, its key, the View menu and the Camera > Transform
// button levels the live Shot camera with no key, no project change (serialized bytes, unsaved flag) and no undo step; a followed
// campath hands over at its levelled pose; the Player camera is left alone; a rebinding is followed; before / after screenshots.
static class LevelViewVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 // The Properties pages are not all in the visual tree (only the selected page is), so controls are found through the logical tree.
 static IEnumerable<T> Logical<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;foreach(var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var x in Logical<T>(c))yield return x;}
 static InputBinding B(string input,bool ctrl=false,bool alt=false,bool shift=false)=>new(input,ctrl,alt,shift);
 static string Json(object o)=>JsonSerializer.Serialize(o);
 public static async Task RunAsync(string root,bool cpuOnly)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Level view verification output must be new.");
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
   File.WriteAllText(Path.Combine(root,"level-view-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=cpuOnly?"cpu":"cpu+studio",Failure=failure,BuildSha256=ProjectSession.Hash(typeof(LevelViewVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Off-screen studio with dispatched actions and key presses; physical input on the user's monitor and a real right-mouse flight are not exercised (the mid-flight binding is checked through Keybinds.Fired). The project default lens is the 103 degree new-project / Lens reset value."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  // ---- the levelled pose
  var tilted=new CameraPose(1200,-800,350,35,-8,17.5,62);var level=CameraLevel.Of(tilted);
  Require(CineProject.DefaultFov==103&&new CineProject().ShotCameraFov==CineProject.DefaultFov&&new CineProject().PlayerCameraFov==CineProject.DefaultFov,"The project default lens is 103 degrees, the value a new project starts with");
  Require(level==new CameraPose(1200,-800,350,35,-8,0,CineProject.DefaultFov),$"Level view keeps position, yaw and pitch and sets roll 0 and FOV {CineProject.DefaultFov}: {level}");
  Require(CameraLevel.Of(level)==level&&CameraLevel.IsLevel(level)&&!CameraLevel.IsLevel(tilted)&&!CameraLevel.IsLevel(tilted with{Roll=0})&&!CameraLevel.IsLevel(tilted with{Fov=CineProject.DefaultFov}),"Levelling twice changes nothing; a pose with only the roll or only the lens off is not level");
  var threw=false;try{CameraMath.ValidatePose(CameraLevel.Of(new CameraPose(-1e5,2e5,-3e4,-179.9,89,-180,10)));}catch(InvalidDataException){threw=true;}Require(!threw,"The levelled pose of an extreme valid pose is still valid");
  // ---- keybinds
  Keybinds.StorageFolder=Path.Combine(root,"keybinds");Keybinds.Load();
  // the studio's fixed shortcuts outside the keybinds table: G / R object move / rotate, Ctrl+C / Ctrl+V scene keys, F9 eases, Ctrl+Alt+H, Space, Delete
  InputBinding[] fixedKeys=[B("G"),B("R"),B("C",ctrl:true),B("V",ctrl:true),B("F9"),B("F9",shift:true),B("F9",ctrl:true,shift:true),B("H",ctrl:true,alt:true),B("Space"),B("Delete")];
  Require(fixedKeys.Contains(B("R")),"R is not free: it is the studio's fixed object-rotate shortcut (G / R), so Level view takes another key");
  Require(Keybinds.Describe(LevelView)=="X","Default: X (between the Z / C tilt keys) levels the view");
  Require(Keybinds.Validate(Keybinds.Defaults) is null,"The defaults still have no conflicts");
  var mine=Keybinds.Defaults[LevelView];var clashes=Keybinds.Defaults.Where(p=>p.Key!=LevelView).SelectMany(p=>p.Value.Where(b=>mine.Any(m=>m.Input==b.Input)).Select(b=>$"{b} on {p.Key}")).ToArray();
  Require(clashes.Length==0,"No other default uses X with any modifier"+(clashes.Length>0?": "+string.Join(", ",clashes):""));
  Require(!mine.Any(fixedKeys.Contains)&&!mine.Any(b=>fixedKeys.Any(f=>f.Input==b.Input)),"The default is none of the studio's fixed shortcuts");
  Require(Keybinds.Fired(Key.X,ModifierKeys.None).SequenceEqual([LevelView])&&Keybinds.Fired(Key.X,ModifierKeys.None,true).SequenceEqual([LevelView])&&Keybinds.Fired(Key.X,ModifierKeys.Control).Length==0,
   "X fires only Level view, also while flying (right mouse held); Ctrl+X fires nothing");
  Require(Keybinds.FiredMouse(MouseButton.Middle,ModifierKeys.None).SequenceEqual([AddKey])&&Keybinds.Describe(AddKey)=="Mouse 3 / K"&&Keybinds.FiredMouse(MouseButton.XButton2,ModifierKeys.None).SequenceEqual([PlayPath])&&Keybinds.Describe(MoveUp)=="Space"&&Keybinds.Describe(MoveDown)=="Ctrl"
   &&Keybinds.Describe(RollLeft)=="Z / Q"&&Keybinds.Describe(RollRight)=="C / E"&&Keybinds.Describe(ToggleUi)=="Tab"&&Keybinds.Describe(Stop)=="Backspace"&&Keybinds.Describe(ReplaceKey)=="U"&&Keybinds.Describe(ApplyKeyView)=="T",
   "The camera controls are unchanged: Mouse 3 / K key, Mouse 5 cinematic, Space up, Ctrl down, Z/Q and C/E tilt, Tab fly mode, Backspace stop, U / T key reuse");
  Require(Keybinds.Groups.Single(g=>g.Name=="Camera").Actions.Contains(LevelView)&&Keybinds.Groups.SelectMany(g=>g.Actions).Order().SequenceEqual(Enum.GetValues<KeyAction>())&&!Keybinds.IsHoldAction(LevelView)&&!Keybinds.IsGlobalCommand(LevelView)
   &&!string.IsNullOrEmpty(Keybinds.Detail(LevelView))&&Keybinds.Label(LevelView)=="Level view (roll 0, default lens)"&&Enum.GetValues<KeyAction>().Select(Keybinds.Label).Distinct().Count()==Enum.GetValues<KeyAction>().Length,
   "Level view is a rebindable command in the Camera group of Controls & keybinds, with its own label and a description");
  stats["Detail"]=Keybinds.Detail(LevelView);
  var old=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"AddKey\":[{\"input\":\"MiddleMouse\"}]}}"));
  Require(old.Notes.Length==0&&old.Map[LevelView].SequenceEqual([B("X")]),"An older keybinds.json without the action gets the X default");
  var taken=Keybinds.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Info\":[{\"input\":\"X\"}]}}"));
  Require(taken.Map[LevelView].Count==0&&taken.Map[Info].SequenceEqual([B("X")])&&taken.Notes.Any(n=>n.StartsWith(Keybinds.Label(LevelView),StringComparison.Ordinal)),"A file that already uses X keeps it; Level view is left unbound and the load note says why");
  var round=Keybinds.Parse(Keybinds.Serialize(Keybinds.Snapshot(),Keybinds.FlySpeedCmS,Keybinds.LookSensitivity));Require(round.Map[LevelView].SequenceEqual([B("X")])&&round.Notes.Length==0,"The binding saves and loads");
  Keybinds.StorageFolder=null;
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Level view check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var ed=w.Editor;w.SelectTab(0);w.ShowPropertySection("camera");w.SelectPlayer(w.MatchForChecks.RecordingPlayer>=0?w.MatchForChecks.RecordingPlayer:0);
   async Task Shot(string name,string label){w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);var png=Path.Combine(root,name);await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),label);}
   // a campath with two tilted, zoomed keys, so there is history and keys that must not change
   var k1=new CameraPose(-1450,2100,420,-60,-6,14,70);var k2=new CameraPose(-1200,2400,430,-40,-4,10,85);
   w.SetFreePoseForChecks(k1);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(k2);w.SeekTo(466000);w.AddKey();
   string Keys()=>Json(ed.Shots);byte[] Doc()=>CineProjectStore.Serialize(w.Project);
   // ---- (a) the binding levels the live Shot camera: no key, no project change, no undo step
   var pov=w.MatchForChecks.PovCameraOrLastValid(w.SelectedPlayer,464000,CineProject.DefaultFov).Pose;var tilted=pov with{Roll=18,Fov=60};stats["View"]=pov.ToString();w.SetFreePoseForChecks(tilted);w.SeekTo(464000);
   Require(w.SaveProject()&&!w.Dirty,"The project is saved first, so any project change would show as unsaved");
   foreach(var section in Logical<Expander>(w).Where(e=>e.Name is "CameraTransformSection" or "CameraLensSection"))section.IsExpanded=true;
   await Shot("level-view-before.png","Screenshot before: the Shot camera tilted 18 degrees at a 60 degree lens");
   var doc=Doc();var keys=Keys();var depth=ed.UndoDepth;var steps=w.UndoStepsForChecks;var sceneEdits=w.SceneKeys.Edits;var time=w.TimeMs;
   w.Dispatch(LevelView);var expected=tilted with{Roll=0,Fov=CineProject.DefaultFov};
   Require(w.FreePose==expected&&w.Current?.Camera==expected&&w.Tab==0&&w.TimeMs==time,$"Level view sets roll 0 and FOV {CineProject.DefaultFov} on the live Shot camera; position, yaw, pitch and the playhead stay ({w.FreePose})");
   Require(Doc().AsSpan().SequenceEqual(doc)&&!w.Dirty,"No project change: the serialized project is byte-identical and the project stays saved (no unsaved mark)");
   Require(Keys()==keys&&ed.Active.Keys.Count==2&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps&&w.SceneKeys.Edits==sceneEdits,"No key is added or changed and there is no undo step (camera, scene and combined histories unchanged)");
   Require(w.StatusText.StartsWith("View levelled",StringComparison.Ordinal),$"Status: \"{w.StatusText}\"");stats["StatusLevel"]=w.StatusText;
   Require(w.LensValueForChecks==CineProject.DefaultFov,"The Lens field shows the default lens");
   await Shot("level-view-after.png","Screenshot after: the same view levelled at the default lens");
   w.Dispatch(Undo);Require(w.FreePose==expected&&ed.Active.Keys.Count==1,"Undo steps back the last real edit (the second key), not the levelling");w.Dispatch(Redo);Require(Keys()==keys,"Redo restores it");
   w.Dispatch(LevelView);Require(w.FreePose==expected&&w.StatusText.Contains("already level",StringComparison.Ordinal),$"Levelling a level view says so: \"{w.StatusText}\"");
   // ---- (b) the key handler, the View menu and the Camera > Transform button
   w.SetFreePoseForChecks(tilted);var dirty=w.Dirty;doc=Doc();Keyboard.ClearFocus();
   Require(w.KeyDownForChecks(Key.X,ModifierKeys.None)&&w.FreePose==expected&&w.Dirty==dirty&&Doc().AsSpan().SequenceEqual(doc),"X through the studio's key handler levels the view, project untouched");
   Require(!w.KeyDownForChecks(Key.X,ModifierKeys.Control)||w.FreePose==expected,"Ctrl+X does not level anything else");
   var view=Find<Menu>(w).First().Items.OfType<MenuItem>().Single(m=>(m.Header as string)=="View");var item=view.Items.OfType<MenuItem>().SingleOrDefault(m=>(m.Header as string)=="Level view");
   Require(item?.InputGestureText==Keybinds.Describe(LevelView),"The View menu lists Level view with its key");
   w.SetFreePoseForChecks(tilted);item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Require(w.FreePose==expected,"View › Level view levels the view");
   var button=Logical<Button>(w).SingleOrDefault(b=>b.Name=="CameraLevelView");
   Require(button is not null&&(button.ToolTip as string ?? "").Contains(Keybinds.Describe(LevelView),StringComparison.Ordinal),"Camera › Transform has a Level view button whose tooltip names the key");
   w.SetFreePoseForChecks(tilted);button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Require(w.FreePose==expected,"The Level view button levels the view");
   // ---- (c) a followed campath hands over at its levelled pose; the keys stay
   w.SeekTo(464000);w.Dispatch(ResetToPath);Require(w.FollowPath,"The camera follows the camera");var path=ed.PathPose(464000)!;
   Require(Math.Abs(path.Roll)>1&&Math.Abs(path.Fov-CineProject.DefaultFov)>1,$"The camera's pose at 464 s is tilted and zoomed ({path})");keys=Keys();depth=ed.UndoDepth;steps=w.UndoStepsForChecks;
   w.Dispatch(LevelView);Require(!w.FollowPath&&w.FreePose==CameraLevel.Of(path)&&w.Current?.Camera==CameraLevel.Of(path)&&Keys()==keys&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps,"While following a camera the camera leaves the path at the path's view, levelled; the keys and history stay");
   // ---- (d) the Player camera is the recorded view: left alone
   w.SelectTab(1);await Task.Delay(50);var recorded=w.Current!.Camera;var free=w.FreePose;doc=Doc();dirty=w.Dirty;var fov=w.Project.PlayerCameraFov;
   w.Dispatch(LevelView);Require(w.Tab==1&&w.Current!.Camera==recorded&&w.FreePose==free&&w.Project.PlayerCameraFov==fov&&w.Dirty==dirty&&Doc().AsSpan().SequenceEqual(doc),"In the Player camera Level view changes nothing: the recorded view, its lens and the project stay");
   Require(w.StatusText.Contains("Shot camera",StringComparison.Ordinal),$"and the status says it works on the Shot camera: \"{w.StatusText}\"");stats["StatusPlayer"]=w.StatusText;
   w.SelectTab(0);
   // ---- (e) a rebinding is followed
   Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[LevelView]=[B("B")]}) is null,"Level view rebinds to B");
   w.SetFreePoseForChecks(tilted);Keyboard.ClearFocus();w.KeyDownForChecks(Key.X,ModifierKeys.None);Require(w.FreePose==tilted,"X no longer levels once rebound");
   Require(w.KeyDownForChecks(Key.B,ModifierKeys.None)&&w.FreePose==expected,"B levels the view");
   Keybinds.ResetDefaults();Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
