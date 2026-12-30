using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.KeyAction;
namespace ValorantMvm;
// --verify-save-while-rendering <new-dir> [cpu|studio]: Save and Save As while a render runs (default: both parts).
// CPU: RenderLock (Save is the only key action allowed while rendering; Ctrl+S fires it by default; the menu lock leaves the menu bar
// and the kept File items usable and locks every other item and top-level menu, separators untouched).
// Studio (without "cpu"): the real studio off-screen renders a work-area PNG sequence; during it Ctrl+S, File › Save project and Save As
// write the visible state (the same document an idle save writes), the title's * marker clears and the title follows Save As, every other
// action and menu stays locked, the render completes with frames identical to a render without saves, menus come back afterwards, the
// thumbnail is written once the render ends, and a save followed by a cancelled render stays clean. Screenshot during a render.
static class SaveWhileRenderingVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static string Json(object o)=>JsonSerializer.Serialize(o);
 static string Header(MenuItem m)=>m.Header as string ?? "";
 static void Invoke(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
 // The saved document without the fields a save itself sets (modified time; for Save As also the new name and creation time).
 static string Norm(CineProject p,bool renamed=false){var c=p.Copy();c.ModifiedUtc=default;if(renamed){c.Name="";c.CreatedUtc=default;}return Encoding.UTF8.GetString(CineProjectStore.Serialize(c));}
 public static async Task RunAsync(string root,string scope)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Save while rendering verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   if(scope is not("all" or "cpu" or "studio"))throw new ArgumentException("Scope must be cpu, studio or all.");
   if(scope!="studio")Cpu(root,Require,stats);
   if(scope!="cpu"){if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");window=await Studio(root,Require,stats,images);}
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"save-while-rendering-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=scope,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(SaveWhileRenderingVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Off-screen studio with dispatched keys and raised menu clicks; Save As uses the internal path overload because the file dialog cannot run off-screen. Raster renders only (the save path does not touch the renderer)."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(string root,Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  Keybinds.StorageFolder=Path.Combine(root,"keybinds");Keybinds.Load();
  Require(Keybinds.Fired(Key.S,ModifierKeys.Control).SequenceEqual([Save])&&Keybinds.Describe(Save)=="Ctrl+S","Ctrl+S fires Save project by default (unchanged binding)");
  var allowed=Enum.GetValues<KeyAction>().Where(RenderLock.AllowedWhileRendering).ToArray();
  Require(allowed.SequenceEqual([Save]),"Save is the only key action allowed while a render runs: "+string.Join(", ",allowed));
  Require(Keybinds.Validate(Keybinds.Defaults) is null,"The default keybinds still have no conflicts");
  Keybinds.StorageFolder=null;
  MenuItem I(string h)=>new(){Header=h};
  var menu=new Menu();var file=I("File");var fresh=I("New project…");var open=I("Open project…");var save=I("Save project");var saveAs=I("Save project as…");var sounds=new MenuItem{Header="Replay sounds",IsCheckable=true};var exit=I("Exit");
  foreach(var o in new object[]{fresh,open,new Separator(),save,saveAs,new Separator(),sounds,exit})file.Items.Add(o);var edit=I("Edit");edit.Items.Add(I("Undo"));var render=I("Render");render.Items.Add(I("Render…"));
  menu.Items.Add(file);menu.Items.Add(edit);menu.Items.Add(render);
  var locks=RenderLock.MenuLocks(menu,save,saveAs,sounds);stats["CpuMenuLocks"]=locks.Select(l=>l is MenuItem m?Header(m):l.GetType().Name).ToArray();
  Require(locks.SequenceEqual(new FrameworkElement[]{fresh,open,exit,edit,render}),"The menu lock covers New, Open, Exit and the Edit and Render menus; the menu bar, File, Save, Save As and the self-managed sounds item stay out of it");
  Require(!locks.Any(l=>l is Separator||ReferenceEquals(l,menu)||ReferenceEquals(l,file)),"Separators, the menu bar and the File menu itself are never locked");
  Require(RenderLock.MenuLocks(menu).SequenceEqual(new FrameworkElement[]{file,edit,render}),"With nothing kept the lock is every top-level menu");
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.Video=false;RenderSettings.CustomFrameRate="30";
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Save while rendering check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var match=w.MatchForChecks;var duration=match.DurationMs;
   w.SelectTab(0);w.SelectPlayer(match.RecordingPlayer>=0?match.RecordingPlayer:0);
   var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,0,75);var p3=new CameraPose(1800,-300,420,80,-2,0,70);
   w.SetFreePoseForChecks(p1);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(p2);w.SeekTo(463000);w.AddKey();w.SetFreePoseForChecks(p3);w.SeekTo(464000);w.AddKey();
   // the opened project applies its own render settings, so the PNG-sequence settings are set after it opens
   RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.Video=false;RenderSettings.CustomFrameRate="30";RenderSettings.Speed=1;RenderSettings.TimeCurve=null;RenderSettings.Freezes=null;RenderSettings.CameraData=false;
   w.Timeline.SetWorkArea(new ReplayWorkArea(462000,464000),true);w.SeekTo(463000);w.Refresh();
   var name=w.Project.Name;var original=w.Session!.PathName;
   Require(w.Dirty&&w.Title.StartsWith("* "+name+" — ",StringComparison.Ordinal),$"Unsaved edits show the * marker in the title: \"{w.Title}\"");stats["TitleBefore"]=w.Title;
   // ---- menus as found before any render
   var menu=Find<Menu>(w).First();MenuItem Top(string h)=>menu.Items.OfType<MenuItem>().Single(m=>Header(m)==h);var file=Top("File");
   MenuItem FileItem(string prefix)=>file.Items.OfType<MenuItem>().Single(m=>Header(m).StartsWith(prefix,StringComparison.Ordinal));
   var save=file.Items.OfType<MenuItem>().Single(m=>Header(m)=="Save project");var saveAs=FileItem("Save project as");var sounds=FileItem("Replay sounds");var play=FileItem("Play yourself from here");var playEnabled=play.IsEnabled;var others=file.Items.OfType<MenuItem>().Where(m=>m!=save&&m!=saveAs&&m!=sounds&&m!=play).ToArray();
   var tops=menu.Items.OfType<MenuItem>().Where(m=>m!=file).ToArray();var soundsEnabled=sounds.IsEnabled;stats["FileItems"]=file.Items.OfType<MenuItem>().Select(Header).ToArray();stats["TopMenus"]=tops.Select(Header).ToArray();stats["SoundsItemEnabledIdle"]=soundsEnabled;
   Require(menu.IsEnabled&&others.Length>=7&&others.All(m=>m.IsEnabled)&&tops.Length>=5&&tops.All(m=>m.IsEnabled)&&save.IsEnabled&&saveAs.IsEnabled,"Before a render every menu is usable");Require(playEnabled==(PlayYourself.FindPlayer() is not null),"Play yourself from here is usable only when val-sim is there");
   // ---- render A: Ctrl+S, File › Save project and Save As while it runs
   var before=w.SnapshotForChecks();var keysBefore=Json(w.Editor.Active.Keys);
   var renderA=w.RenderSequenceAsync(true,false);Require(w.IsRendering,"The work-area render starts");
   await Task.Delay(400);Require(w.IsRendering&&w.ProgressOverlay.IsRunning,"Still rendering 0.4 s later");
   // other actions stay blocked
   w.AddKey();w.SeekTo(470000);w.SelectTab(1);w.Dispatch(Undo);w.Dispatch(DeleteKey);Keyboard.ClearFocus();w.KeyDownForChecks(Key.K,ModifierKeys.None);w.KeyDownForChecks(Key.Z,ModifierKeys.Control);w.KeyDownForChecks(Key.F12,ModifierKeys.None);
   Require(Json(w.Editor.Active.Keys)==keysBefore&&w.TimeMs==463000&&w.Tab==0&&w.IsRendering,"While rendering, add key, seek, tab switch, undo, delete key, K, Ctrl+Z and F12 change nothing");
   Require(menu.IsEnabled&&file.IsEnabled&&save.IsEnabled&&saveAs.IsEnabled,"While rendering the menu bar, File, Save project and Save project as stay usable");
   var stillOpen=others.Where(m=>m.IsEnabled).Select(Header).Concat(tops.Where(m=>m.IsEnabled).Select(Header)).Concat(sounds.IsEnabled?[Header(sounds)]:[]).Concat(play.IsEnabled?[Header(play)]:[]).ToArray();
   Require(stillOpen.Length==0,"While rendering every other File item (New, Open, Open recent, Import, Attach, Remove, Replay sounds, Close, Exit) and every other menu (Edit, View, Scene, Timeline, Render, Help) is disabled"+(stillOpen.Length>0?": "+string.Join(", ",stillOpen):""));
   Invoke(FileItem("New project"));Invoke(FileItem("Close project"));
   Require(w.IsRendering&&w.Session?.PathName==original&&!w.ReturnToStart,"A click forced on New project or Close project is still refused while rendering");
   Keyboard.ClearFocus();var savedByKey=w.KeyDownForChecks(Key.S,ModifierKeys.Control);
   Require(savedByKey&&w.IsRendering&&!w.Dirty&&w.Title==name+" — Valorant Director",$"Ctrl+S saves while the render runs and the title loses its * marker: \"{w.Title}\"");stats["TitleAfterCtrlS"]=w.Title;stats["StatusAfterCtrlS"]=w.StatusText;
   var onDisk=CineProjectStore.Read(original,duration);
   Require(Norm(onDisk)==Norm(before),"The saved document is exactly the visible state from before the render (keys, playhead, work area, render settings, look)");
   Require(onDisk.Shots.SelectMany(s=>s.Keys).Count()==3&&onDisk.PlayheadMs==463000&&onDisk.WorkArea==new ReplayWorkArea(462000,464000),"It holds the three keys, the 463 s playhead and the 462–464 s work area");
   Require(w.Session!.SavedHash==CineProjectStore.Hash(File.ReadAllBytes(original)),"The session's saved hash matches the file, so the next save is not refused as an external edit");
   Require(w.StatusText.StartsWith("Project saved",StringComparison.Ordinal),$"Status: \"{w.StatusText}\"");
   var modified=onDisk.ModifiedUtc;await Task.Delay(20);Invoke(save);var again=CineProjectStore.Read(original,duration);
   Require(w.IsRendering&&!w.Dirty&&again.ModifiedUtc>modified&&Norm(again)==Norm(before),"File › Save project also saves while rendering");
   var asPath=Path.Combine(store.ProjectsFolder,"Saved while rendering.mvmcine");var thumbAs=CineProjectStore.ThumbnailPath(asPath);var thumbOriginal=CineProjectStore.ThumbnailPath(original);var originalThumbBefore=File.Exists(thumbOriginal)?File.GetLastWriteTimeUtc(thumbOriginal):(DateTime?)null;
   Require(w.SaveProjectAs(asPath)&&w.IsRendering&&w.Session!.PathName==asPath&&!w.Dirty&&w.Title=="Saved while rendering — Valorant Director",$"Save As writes a new project while rendering; the studio now edits it and the title follows: \"{w.Title}\"");stats["TitleAfterSaveAs"]=w.Title;
   var asDisk=CineProjectStore.Read(asPath,duration);Require(Norm(asDisk,true)==Norm(before,true),"The Save As copy holds the same visible state");
   Require(File.Exists(original)&&Norm(CineProjectStore.Read(original,duration))==Norm(before),"The original project file is left as saved");
   Require(!File.Exists(thumbAs),"No thumbnail is captured while the render owns the GPU");
   Require(w.IsRendering&&menu.IsEnabled&&others.All(m=>!m.IsEnabled)&&tops.All(m=>!m.IsEnabled)&&!sounds.IsEnabled&&!play.IsEnabled,"After the saves everything else is still locked");
   var outA=await renderA.WaitAsync(TimeSpan.FromMinutes(5));
   Require(outA is not null&&Directory.Exists(outA)&&File.Exists(Path.Combine(outA,"proof.json")),"Render A completes after the saves: "+w.StatusText);
   var framesA=Directory.GetFiles(outA!,"frame-*.png").Order(StringComparer.Ordinal).ToArray();Require(framesA.Length==60,$"It wrote 60 frames (2 s at 30 fps): {framesA.Length}");
   Require(!w.IsRendering&&!w.Dirty&&w.Title=="Saved while rendering — Valorant Director","After the render the project is still saved: no * marker");
   Require(others.All(m=>m.IsEnabled)&&tops.All(m=>m.IsEnabled)&&save.IsEnabled&&saveAs.IsEnabled&&sounds.IsEnabled==soundsEnabled&&play.IsEnabled==playEnabled,"After the render every menu item is back as before (Replay sounds and Play yourself keep their own availability)");
   for(var i=0;i<200&&!File.Exists(thumbAs);i++)await Task.Delay(50);Require(File.Exists(thumbAs),"The deferred thumbnail of the Save As project is written once the render ends");
   var originalThumbAfter=File.Exists(thumbOriginal)?File.GetLastWriteTimeUtc(thumbOriginal):(DateTime?)null;stats["OriginalThumbnail"]=new{Before=originalThumbBefore,After=originalThumbAfter};
   Require(originalThumbAfter is { } after&&(originalThumbBefore is null||after>originalThumbBefore),"The original project saved during the render gets its thumbnail too (one readback serves both)");
   // an idle save of the same state writes the same document
   var idlePath=Path.Combine(store.ProjectsFolder,"Saved idle.mvmcine");Require(w.SaveProjectAs(idlePath),"An idle Save As after the render");
   Require(Norm(CineProjectStore.Read(idlePath,duration),true)==Norm(asDisk,true),"The document saved during the render equals the one saved idle afterwards");
   // ---- render B without saves: identical frames
   var outB=await w.RenderSequenceAsync(true,false).WaitAsync(TimeSpan.FromMinutes(5));Require(outB is not null&&Directory.Exists(outB),"Render B (no saves) completes");
   var framesB=Directory.GetFiles(outB!,"frame-*.png").Order(StringComparer.Ordinal).ToArray();
   string H(string f)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));var differ=framesA.Zip(framesB).Count(p=>H(p.First)!=H(p.Second));stats["FramesDifferingAvsB"]=differ;
   Require(framesB.Length==framesA.Length&&differ==0,$"Every frame of the render with saves is byte-identical to the render without ({differ} differ)");
   // ---- render C: an edit, File › Save project while rendering, then cancel
   w.SetFreePoseForChecks(p3 with{X=2100});w.SeekTo(470000);w.AddKey();w.SeekTo(463000);w.Refresh();Require(w.Dirty&&w.Title.StartsWith("* ",StringComparison.Ordinal),"A new key marks the project unsaved again");
   var beforeC=w.SnapshotForChecks();var renderC=w.RenderSequenceAsync(true,false);await Task.Delay(300);Require(w.IsRendering,"Render C runs");
   Invoke(save);Require(w.IsRendering&&!w.Dirty&&!w.Title.StartsWith("*",StringComparison.Ordinal)&&Norm(CineProjectStore.Read(w.Session!.PathName,duration))==Norm(beforeC),"File › Save project during render C saves the four-key state and clears the marker");
   Require(CineProjectStore.Read(w.Session!.PathName,duration).Shots.SelectMany(s=>s.Keys).Count()==4,"The saved file has the fourth key");
   w.Refresh();var start=w.Gpu.RenderCallbacks;for(var i=0;i<60&&w.Gpu.RenderCallbacks<start+1;i++)await Task.Delay(30);
   var png=Path.Combine(root,"studio-save-while-rendering.png");await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),"Screenshot of the studio rendering right after the save");
   Keyboard.ClearFocus();w.KeyDownForChecks(Key.Escape,ModifierKeys.None);var outC=await renderC.WaitAsync(TimeSpan.FromMinutes(5));
   Require(outC is null&&!w.IsRendering&&!w.Dirty&&!w.Title.StartsWith("*",StringComparison.Ordinal),"Cancelling the render afterwards leaves the project saved: "+w.StatusText);
   Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
