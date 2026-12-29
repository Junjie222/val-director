using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-clean-playback <new-dir> [cpu|studio]: overlays hide while Play cinematic runs and come back exactly on pause, stop or the end.
// CPU: CleanPlayback.Active over every playing / campath / rendering / setting combination, the MVM_CLEAN_PLAYBACK_OFF=1 escape hatch,
// and the per-user setting file (default on with no file, saves and loads, an unusable file keeps the default and is left untouched).
// Studio: the real studio off-screen with campath lines, player tags, an object gizmo and the mode chip shown; Play cinematic hides them
// all while the overlay settings, project bytes and history stay; pause, stop and the campath's end restore them exactly; an overlay
// changed mid-cinematic is followed afterwards; the setting off keeps every overlay as before; the panels stay; screenshots.
static class CleanPlaybackVerification
{
 public static async Task RunAsync(string root,string scope)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Clean playback verification output must be new.");
  if(scope is not ("all" or "cpu" or "studio"))throw new ArgumentException("Scope must be cpu, studio or omitted.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   if(scope!="studio")Cpu(root,Require,stats);
   if(scope!="cpu"){if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");window=await Studio(root,Require,stats,images);}
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   CleanPlayback.EnvironmentOffForChecks=null;
   File.WriteAllText(Path.Combine(root,"clean-playback-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=scope,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(CleanPlaybackVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Off-screen studio with dispatched actions; physical Mouse 5 input on the user's monitor is not exercised (Play cinematic is called as the binding does). Side panels are deliberately left as they are."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  // ---- when the view is clean
  CleanPlayback.EnvironmentOffForChecks=false;var combos=0;
  foreach(var setting in new[]{false,true})foreach(var playing in new[]{false,true})foreach(var path in new[]{false,true})foreach(var rendering in new[]{false,true})
  {var expected=setting&&playing&&path&&!rendering;Require(CleanPlayback.Active(setting,playing,path,rendering)==expected,$"setting {setting}, playing {playing}, camera {path}, rendering {rendering}: clean = {expected}");combos++;}
  stats["Combinations"]=combos;
  Require(CleanPlayback.Active(true,true,true,false),"Clean only while Play cinematic plays with the setting on and no render running");
  Require(CleanPlayback.EnvironmentOff(n=>n=="MVM_CLEAN_PLAYBACK_OFF"?"1":null)&&!CleanPlayback.EnvironmentOff(n=>null)&&!CleanPlayback.EnvironmentOff(n=>"0")&&!CleanPlayback.EnvironmentOff(n=>""),"MVM_CLEAN_PLAYBACK_OFF=1 (and only 1) is the escape hatch");
  CleanPlayback.EnvironmentOffForChecks=true;Require(!CleanPlayback.Active(true,true,true,false)&&CleanPlayback.Off,"With the escape hatch set nothing is ever hidden");CleanPlayback.EnvironmentOffForChecks=null;
  // ---- the per-user setting
  var folder=Path.Combine(root,"preferences");Keybinds.StorageFolder=folder;
  Require(StudioPreferences.FilePath==Path.Combine(folder,"studio-preferences.json"),"The setting lives beside keybinds.json, in studio-preferences.json");
  Require(StudioPreferences.AutoHideOverlaysInCinematic&&StudioPreferences.LoadWarning is null&&!File.Exists(StudioPreferences.FilePath),"Default on with no file; reading it writes nothing");
  Require(StudioPreferences.SetAutoHideOverlaysInCinematic(false) is null&&File.Exists(StudioPreferences.FilePath)&&!StudioPreferences.Parse(File.ReadAllBytes(StudioPreferences.FilePath)),"Turning it off saves false");
  stats["File"]=Encoding.UTF8.GetString(File.ReadAllBytes(StudioPreferences.FilePath));
  StudioPreferences.Load();Require(!StudioPreferences.AutoHideOverlaysInCinematic,"A fresh load reads it back off");
  Require(StudioPreferences.SetAutoHideOverlaysInCinematic(true) is null&&StudioPreferences.Parse(File.ReadAllBytes(StudioPreferences.FilePath))&&StudioPreferences.AutoHideOverlaysInCinematic,"Turning it on saves true");
  Require(StudioPreferences.Parse(StudioPreferences.Serialize(false))==false&&StudioPreferences.Parse(StudioPreferences.Serialize(true)),"The file round-trips");
  Require(StudioPreferences.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-studio-preferences\",\"version\":1}"))&&StudioPreferences.Parse(Encoding.UTF8.GetBytes("{\"format\":\"mvm-studio-preferences\",\"version\":1,\"autoHideOverlaysInCinematic\":false,\"later\":3}"))==false,"A missing value is the default (on); unknown later fields are ignored");
  foreach(var bad in new[]{"not json","{\"format\":\"other\",\"version\":1}","{\"format\":\"mvm-studio-preferences\",\"version\":99}","{\"format\":\"mvm-studio-preferences\",\"version\":1,\"autoHideOverlaysInCinematic\":\"yes\"}","[]"})
  {var threw=false;try{StudioPreferences.Parse(Encoding.UTF8.GetBytes(bad));}catch(InvalidDataException){threw=true;}Require(threw,"Refused as unusable: "+bad);}
  var corrupt=Path.Combine(root,"corrupt");Directory.CreateDirectory(corrupt);var junk=Encoding.UTF8.GetBytes("{\"format\":\"mvm-studio-preferences\",\"version\":1,\"autoHideOverlaysInCinematic\":fals");File.WriteAllBytes(Path.Combine(corrupt,"studio-preferences.json"),junk);
  Keybinds.StorageFolder=corrupt;Require(StudioPreferences.AutoHideOverlaysInCinematic&&StudioPreferences.LoadWarning is { Length:>0}&&File.ReadAllBytes(Path.Combine(corrupt,"studio-preferences.json")).AsSpan().SequenceEqual(junk),"An unusable file gives the default (on) with a note and is left byte-for-byte as it was");
  stats["CorruptNote"]=StudioPreferences.LoadWarning;
  Keybinds.StorageFolder=null;
  if(NativePlacement.Offscreen)Require(!StudioPreferences.FilePath.StartsWith(Keybinds.UserFolder,StringComparison.OrdinalIgnoreCase),"Off-screen runs never read or write the user's own settings folder");
 }
 // Every overlay the user sees, and the settings behind them.
 static string Overlays(StudioWindow w,CheckBox campaths,CheckBox tags)=>$"cameras drawn {w.CampathsDrawn} · tags {(w.TagsShown>0?"shown":"none")} · gizmo {w.GizmoShown} · mode chip {w.ModeChipShown} · crosshair {w.CrosshairShown} · settings cameras {campaths.IsChecked} tags {tags.IsChecked} · panels hidden {w.PanelsHidden}";
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;CleanPlayback.EnvironmentOffForChecks=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Clean playback check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var ed=w.Editor;var rec=w.MatchForChecks.RecordingPlayer>=0?w.MatchForChecks.RecordingPlayer:0;w.SelectTab(0);w.SelectPlayer(rec);
   var campaths=w.ShowCampathsBox;var tags=w.ShowTagsBox;var toggle=w.CleanPlaybackBox;
   static IEnumerable<DependencyObject> Up(DependencyObject? d){while(d is not null){yield return d;d=LogicalTreeHelper.GetParent(d)??(d as FrameworkElement)?.Parent;}}
   Require(toggle.Name=="CleanPlaybackToggle"&&(toggle.Content as string)=="Hide overlays while a cinematic plays"&&toggle.IsChecked==true&&w.AutoHideOverlays&&(toggle.ToolTip as string ?? "").Length>0,"Overlays › Viewport overlays has \"Hide overlays while a cinematic plays\", on by default, with a tooltip");
   Require(Up(toggle).OfType<Expander>().Any(e=>e.Name=="OverlaysSection")&&Up(toggle).OfType<StackPanel>().Any(p=>p.Name=="OverlaysPage")&&Up(campaths).OfType<Expander>().Any(e=>e.Name=="OverlaysSection"),"The setting sits in Overlays › Viewport overlays, with the overlay toggles");
   Require(w.CleanPlaybackMenuItem is {IsCheckable:true,IsChecked:true},"View › Hide overlays during cinematic is a checked menu item");
   async Task Shot(string name,string label,bool redraw=true){if(redraw)w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);var png=Path.Combine(root,name);await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),label);}
   // a still campath from the recording player's view at 462 s (Clove #968's tag is in it) and a second campath in front of it, so lines show
   var view=w.MatchForChecks.PovCameraOrLastValid(rec,462000,CineProject.DefaultFov).Pose;var mainId=ed.Active.Id;
   w.SetFreePoseForChecks(view);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(view with{Yaw=CameraMath.Wrap(view.Yaw+2)});w.SeekTo(463600);w.AddKey();
   var basis=NativeStage.CameraBasis(view);var f=basis.Forward;f.Normalize();var r=Vector3D.CrossProduct(f,basis.Up);r.Normalize();
   CameraPose Ahead(double side,double drop)=>view with{X=view.X+f.X*700+r.X*side,Y=view.Y+f.Y*700+r.Y*side,Z=view.Z+f.Z*700-drop};
   ed.NewShot("Guide");w.SetFreePoseForChecks(Ahead(-260,60));w.SeekTo(462500);w.AddKey();w.SetFreePoseForChecks(Ahead(260,20));w.SeekTo(463500);w.AddKey();ed.Select(mainId);
   Require(ed.Active.Id==mainId&&ed.Active.Keys.Count==2&&ed.Shots.Count==2,"Two cameras: the active still one and a guide line in front of it");
   w.ObjectPanel.AddDownwardSpotlight();w.SetFreePoseForChecks(view);w.SeekTo(462000);w.Refresh();
   Require(w.ObjectPanel.SelectedId is not null,"A spotlight is selected, so its gizmo shows");
   // ---- (a) paused: every overlay shows
   Require(w.SaveProject()&&!w.Dirty,"The project is saved first, so any project change would show as unsaved");
   var before=Overlays(w,campaths,tags);stats["Paused"]=before;
   Require(w.CampathsDrawn&&w.TagsShown>0&&w.GizmoShown&&w.ModeChipShown&&!w.PanelsHidden&&!w.CleanPlaybackActive,"Paused: camera path lines, player tags, the gizmo and the mode chip show: "+before);
   await Shot("1-paused-overlays.png","Screenshot: paused, overlays shown");
   byte[] Doc()=>CineProjectStore.Serialize(w.Project);var doc=Doc();var depth=ed.UndoDepth;var steps=w.UndoStepsForChecks;var sceneEdits=w.SceneKeys.Edits;
   // ---- (b) Play cinematic hides them; nothing the user set changes
   w.SetSpeedForChecks(.25);// a slow cinematic, so the screenshot and the notification checks happen while it still plays
   w.ToastForChecks("Leftover notification");await Task.Delay(150);Require(w.ToastOpacity>.5,"A notification is showing just before Play");
   w.PlayCinematic();Require(w.IsPlaying&&w.FollowPath&&w.CleanPlaybackActive,"Play cinematic runs the active camera, clean");
   Require(w.ToastOpacity==0,"A notification still fading from before Play is cleared");
   var frames=w.PlaybackFramesForChecks;await Task.Delay(450);
   var playing=Overlays(w,campaths,tags);stats["Playing"]=playing;
   Require(w.PlaybackFramesForChecks>frames&&w.IsPlaying,"Playback advances frames");
   Require(!w.CampathsDrawn&&w.TagsShown==0&&!w.GizmoShown&&!w.ModeChipShown&&!w.CrosshairShown,"While it plays no camera path line, tag, gizmo or mode chip shows: "+playing);
   Require(campaths.IsChecked==true&&tags.IsChecked==true&&!w.PanelsHidden,"The overlay settings stay on and the side panels stay as they are");
   Require(Doc().AsSpan().SequenceEqual(doc)&&!w.Dirty&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps&&w.SceneKeys.Edits==sceneEdits,"No project change and no undo step: the serialized project is byte-identical");
   await Shot("2-cinematic-clean.png","Screenshot: the cinematic playing, clean",false);
   Require(!w.CampathsDrawn&&w.TagsShown==0&&w.IsPlaying,"Still clean after more frames");
   w.ToastForChecks("Key added");var peak=0d;for(var i=0;i<40&&peak<=.5;i++){await Task.Delay(25);peak=Math.Max(peak,w.ToastOpacity);}stats["ToastPeakDuringCinematic"]=peak;Require(peak>.5&&w.CleanPlaybackActive,"A new notification during the cinematic (a key added with Mouse 3) still shows");
   // ---- (c) pause restores exactly
   w.TogglePlay();w.SetSpeedForChecks(1);Require(!w.IsPlaying&&!w.CleanPlaybackActive,"Play / pause pauses the cinematic");
   var paused=Overlays(w,campaths,tags);Require(paused==before,$"Pause restores exactly: {paused}");
   // ---- (d) stop restores exactly and gives the free camera back
   w.SetFreePoseForChecks(view);w.SeekTo(462000);var free=w.FreePose;w.PlayCinematic();await Task.Delay(250);Require(w.CleanPlaybackActive&&w.TagsShown==0,"Playing again is clean again");
   w.StopAndRestore();Require(!w.IsPlaying&&!w.FollowPath&&w.FreePose==free&&!w.CleanPlaybackActive,"Stop gives the free camera back");
   var stopped=Overlays(w,campaths,tags);stats["Stopped"]=stopped;Require(stopped==before,$"Stop restores every overlay exactly: {stopped}");
   // ---- (e) the campath's end restores exactly
   w.SetFreePoseForChecks(view);w.SeekTo(462000);w.PlayCinematic();for(var i=0;i<160&&w.IsPlaying;i++)await Task.Delay(50);
   Require(!w.IsPlaying&&w.TimeMs==ed.Active.Keys[^1].TimeMs&&w.StatusText.StartsWith("Cinematic finished",StringComparison.Ordinal),"The cinematic plays to its last key and stops");
   var ended=Overlays(w,campaths,tags);stats["Ended"]=ended;Require(!w.CleanPlaybackActive&&w.CampathsDrawn&&w.TagsShown>0&&w.GizmoShown&&w.ModeChipShown,$"The end restores every overlay: {ended}");
   await Shot("3-cinematic-ended.png","Screenshot: the cinematic ended, overlays back");
   w.StopAndRestore();w.SetFreePoseForChecks(view);w.SeekTo(462000);
   // ---- (f) the setting off: overlays stay during the cinematic as before; the project is untouched
   doc=Doc();var dirty=w.Dirty;depth=ed.UndoDepth;steps=w.UndoStepsForChecks;
   toggle.IsChecked=false;Require(!w.AutoHideOverlays&&w.CleanPlaybackMenuItem!.IsChecked==false&&!StudioPreferences.AutoHideOverlaysInCinematic&&File.Exists(StudioPreferences.FilePath),"Unticking it turns auto-hide off, ticks the menu off and saves the per-user setting");
   Require(Doc().AsSpan().SequenceEqual(doc)&&w.Dirty==dirty&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps,"The setting is not project content: project bytes, unsaved flag and history unchanged");
   w.SetSpeedForChecks(.25);w.PlayCinematic();await Task.Delay(400);var kept=Overlays(w,campaths,tags);stats["PlayingSettingOff"]=kept;
   Require(w.IsPlaying&&!w.CleanPlaybackActive&&w.CampathsDrawn&&w.TagsShown>0&&w.GizmoShown&&w.ModeChipShown,"With the setting off every overlay stays while the cinematic plays (the previous behaviour): "+kept);
   await Shot("4-cinematic-setting-off.png","Screenshot: the cinematic playing with auto-hide off",false);
   // ---- (g) changing the setting mid-cinematic applies at once
   Require(w.IsPlaying,"The cinematic is still playing when the setting changes");toggle.IsChecked=true;Require(w.CleanPlaybackActive&&!w.CampathsDrawn&&w.TagsShown==0&&!w.GizmoShown&&!w.ModeChipShown&&StudioPreferences.AutoHideOverlaysInCinematic,"Ticking it mid-cinematic hides the overlays at once");w.SetSpeedForChecks(1);
   w.CleanPlaybackMenuItem!.IsChecked=false;w.CleanPlaybackMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Require(!w.AutoHideOverlays&&toggle.IsChecked==false&&w.CampathsDrawn&&w.TagsShown>0,"The View menu item turns it off and the overlays come back at once");
   w.CleanPlaybackMenuItem.IsChecked=true;w.CleanPlaybackMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Require(w.AutoHideOverlays&&toggle.IsChecked==true&&w.CleanPlaybackActive,"and back on");
   w.StopAndRestore();w.SetFreePoseForChecks(view);w.SeekTo(462000);
   // ---- (h) an overlay the user changes mid-cinematic is followed afterwards
   w.PlayCinematic();await Task.Delay(200);tags.IsChecked=false;Require(w.CleanPlaybackActive&&w.TagsShown==0&&!w.CampathsDrawn,"Turning tags off mid-cinematic keeps the view clean");
   w.StopAndRestore();Require(w.TagsShown==0&&tags.IsChecked==false&&w.CampathsDrawn&&w.GizmoShown,"After stopping the tags stay off (the user's change) and the rest come back");
   tags.IsChecked=true;Require(w.TagsShown>0,"Tags back on");
   campaths.IsChecked=false;w.PlayCinematic();await Task.Delay(200);campaths.IsChecked=true;Require(!w.CampathsDrawn,"Turning cameras on mid-cinematic does not draw them yet");
   w.TogglePlay();Require(w.CampathsDrawn&&w.TagsShown>0,"Paused they show, as set");w.StopAndRestore();
   // ---- (i) the Player camera, the escape hatch
   w.PlayCinematic();await Task.Delay(150);w.SelectTab(1);Require(!w.CleanPlaybackActive,"Switching to the Player camera mid-cinematic leaves the camera, so nothing is hidden");w.StopPlayback();w.SelectTab(0);w.StopAndRestore();
   CleanPlayback.EnvironmentOffForChecks=true;w.SetFreePoseForChecks(view);w.SeekTo(462000);w.PlayCinematic();await Task.Delay(200);
   Require(w.IsPlaying&&!w.CleanPlaybackActive&&w.CampathsDrawn&&w.TagsShown>0&&w.GizmoShown&&w.ModeChipShown,"MVM_CLEAN_PLAYBACK_OFF=1 keeps every overlay during the cinematic");
   w.StopAndRestore();CleanPlayback.EnvironmentOffForChecks=false;
   // ---- (j) the depth-of-field focus aid is a viewport overlay too
   w.Composition.FocusAid=1;Require(w.Gpu.FocusAid==1,"The focus aid shows while paused");w.SetFreePoseForChecks(view);w.SeekTo(462000);w.PlayCinematic();await Task.Delay(150);
   Require(w.CleanPlaybackActive&&w.Gpu.FocusAid==0&&w.Composition.FocusAid==1,"It is hidden during the cinematic; its setting stays");
   w.Composition.FocusAid=2;Require(w.Gpu.FocusAid==0,"Choosing another aid mid-cinematic does not show it yet");
   w.TogglePlay();Require(w.Gpu.FocusAid==2,"Paused, the chosen aid shows");w.Composition.FocusAid=0;w.StopAndRestore();
   Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
