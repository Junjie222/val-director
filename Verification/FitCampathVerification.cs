using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static ValorantMvm.KeyAction;
namespace ValorantMvm;
// --verify-fit-campath <new-dir> [cpu]: retime a whole campath.
// CPU: CinematicShotEditor.FitToRange (first..last key onto a range) and ScaleAround (times scaled around a pivot): one undo step each, key
// order, IDs, poses, hard cuts and the interpolation kept, relative timing kept up to whole-ms rounding, times strictly increasing within the
// match (rounding collisions nudged 1 ms apart), refusals that change nothing; the factor parser of the Scale dialog.
// Studio (without "cpu"): the real studio off-screen: both entries in the campath row menu and the Campath options menu, Fit to the work
// area, Scale around the playhead through the factor dialog (cancel and a bad factor change nothing), undo / redo, before / after screenshots.
static class FitCampathVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static CameraPose Pose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
 static string Json(object o)=>JsonSerializer.Serialize(o);
 const string FitHeader="Fit campath to work area",ScaleHeader="Scale campath around playhead…";
 public static async Task RunAsync(string root,bool cpuOnly)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Fit campath verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   Cpu(Require,stats);
   if(!cpuOnly){if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");window=await Studio(root,Require,stats,images);}
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   File.WriteAllText(Path.Combine(root,"fit-campath-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=cpuOnly?"cpu":"cpu+studio",Failure=failure,BuildSha256=ProjectSession.Hash(typeof(FitCampathVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="Off-screen studio with dispatched actions and menu clicks raised as routed events; the factor dialog is answered through a check hook (the modal window itself is the existing Prompt dialog). Key times are whole milliseconds, so relative timing is kept up to rounding; keys that would round onto the same millisecond are kept 1 ms apart."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  const string demo=ReplayClip.ExpectedReplaySha256;const long duration=1_000_000;
  CameraKey K(long t,CameraPose p,bool cut=false)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=t,X=p.X,Y=p.Y,Z=p.Z,Yaw=p.Yaw,Pitch=p.Pitch,Roll=p.Roll,Fov=p.Fov,Cut=cut};
  var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,3,75);var p3=new CameraPose(1800,-300,420,80,-2,0,70);var p4=new CameraPose(2100,-100,460,95,1,-2,66);
  var shot=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Campath 1",DemoId=demo,Keys=[K(10000,p1),K(12500,p2),K(20000,p3,true),K(30000,p4)],Interpolation=CameraInterpolation.EaseInOut};
  var bystander=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Other",DemoId=demo,Keys=[K(50000,p1),K(60000,p2)],Interpolation=CameraInterpolation.Cinematic};
  var ed=new CinematicShotEditor(new List<CameraShot>{shot,bystander},demo,duration,_=>throw new InvalidOperationException("No world in the CPU check."));
  long[] Times()=>ed.Active.Keys.Select(k=>k.TimeMs).ToArray();bool Increasing(long[] t)=>t.Zip(t.Skip(1)).All(p=>p.First<p.Second);
  var ids=ed.Active.Keys.Select(k=>k.Id).ToArray();var poses=ed.Active.Keys.Select(Pose).ToArray();var other=Json(ed.Shots[1]);
  bool Intact()=>ed.Active.Keys.Select(k=>k.Id).SequenceEqual(ids)&&ed.Active.Keys.Select(Pose).SequenceEqual(poses)&&ed.Active.Keys.Select(k=>k.Cut).SequenceEqual([false,false,true,false])&&ed.Active.Interpolation==CameraInterpolation.EaseInOut&&Json(ed.Shots[1])==other;
  // ---- fit: first key -> start, last key -> end, keys in between at the same fraction of the span
  var before=Json(ed.Shots);var depth=ed.UndoDepth;var edits=ed.Edits;var changes=0;ed.Changed+=()=>changes++;
  var ok=ed.FitToRange(100000,140000);
  Require(ok&&Times().SequenceEqual([100000L,105000,120000,140000]),$"Fit 10-30 s onto 100-140 s doubles every gap: {string.Join(",",Times())}");
  Require(Intact(),"Fit keeps the key order, IDs, poses, the hard cut on key 3, the campath's Ease interpolation and leaves the other campath alone");
  Require(ed.UndoDepth==depth+1&&ed.Edits==edits+1&&changes==1&&ed.LastMessage.Contains("fitted",StringComparison.OrdinalIgnoreCase),$"Fit is one undo step with one change notice: \"{ed.LastMessage}\"");stats["FitMessage"]=ed.LastMessage;
  var fitted=Json(ed.Shots);ed.Undo();Require(Json(ed.Shots)==before,"Undo restores the original key times exactly");ed.Redo();Require(Json(ed.Shots)==fitted,"Redo puts the fitted times back");
  depth=ed.UndoDepth;Require(!ed.FitToRange(100000,140000)&&ed.UndoDepth==depth&&Json(ed.Shots)==fitted&&ed.LastMessage.Contains("already",StringComparison.OrdinalIgnoreCase),$"Fitting to the same range again adds no undo step: \"{ed.LastMessage}\"");
  Require(!ed.FitToRange(140000,100000)&&!ed.FitToRange(100000,100000)&&ed.UndoDepth==depth&&Json(ed.Shots)==fitted,"A range whose end is not after its start is refused without an edit");
  Require(!ed.FitToRange(990000,duration+1)&&!ed.FitToRange(-1,5000)&&ed.UndoDepth==depth&&Json(ed.Shots)==fitted,"A range outside the match is refused without an edit");
  Require(!ed.FitToRange(500000,500002)&&ed.UndoDepth==depth&&Json(ed.Shots)==fitted&&ed.LastMessage.Contains("4 keys",StringComparison.Ordinal),$"A range too short to hold 4 keys 1 ms apart is refused: \"{ed.LastMessage}\"");
  Require(ed.FitToRange(500000,500003)&&Times().SequenceEqual([500000L,500000+1,500000+2,500003])&&Intact(),$"A range of exactly 3 ms keeps all 4 keys 1 ms apart in order: {string.Join(",",Times())}");ed.Undo();
  // compressing far: rounding collisions are nudged forward, then back from the end, so the first and last key land exactly on the range
  var crowd=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Crowded",DemoId=demo,Keys=[K(10000,p1),K(29998,p2),K(29999,p3),K(30000,p4)],Interpolation=CameraInterpolation.Linear};
  var ed2=new CinematicShotEditor(new List<CameraShot>{crowd},demo,duration,_=>throw new InvalidOperationException());
  Require(ed2.FitToRange(0,1000)&&ed2.Active.Keys.Select(k=>k.TimeMs).SequenceEqual([0L,998,999,1000]),$"Keys crowded at the end stay in order 1 ms apart: {string.Join(",",ed2.Active.Keys.Select(k=>k.TimeMs))}");
  var crowd2=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Crowded start",DemoId=demo,Keys=[K(10000,p1),K(10001,p2),K(10002,p3),K(30000,p4)],Interpolation=CameraInterpolation.Linear};
  var ed3=new CinematicShotEditor(new List<CameraShot>{crowd2},demo,duration,_=>throw new InvalidOperationException());
  Require(ed3.FitToRange(0,1000)&&ed3.Active.Keys.Select(k=>k.TimeMs).SequenceEqual([0L,1,2,1000]),$"Keys crowded at the start stay in order 1 ms apart: {string.Join(",",ed3.Active.Keys.Select(k=>k.TimeMs))}");
  // uneven gaps: every fraction is kept within rounding
  var uneven=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Uneven",DemoId=demo,Keys=[K(1000,p1),K(1333,p2),K(4567,p3),K(7001,p4),K(9999,p1)],Interpolation=CameraInterpolation.Spline};
  var ed4=new CinematicShotEditor(new List<CameraShot>{uneven},demo,duration,_=>throw new InvalidOperationException());var src=ed4.Active.Keys.Select(k=>k.TimeMs).ToArray();
  Require(ed4.FitToRange(200000,237777),"Fit an uneven campath");var dst=ed4.Active.Keys.Select(k=>k.TimeMs).ToArray();
  var worst=src.Select((t,i)=>Math.Abs((dst[i]-200000)-(t-1000)*37777d/8999)).Max();
  Require(dst[0]==200000&&dst[^1]==237777&&Increasing(dst)&&worst<=0.5,$"Each key keeps its fraction of the span within half a millisecond (worst {worst:0.###} ms)");stats["UnevenWorstMs"]=worst;
  // too few keys
  var lone=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Lone",DemoId=demo,Keys=[K(5000,p1)],Interpolation=CameraInterpolation.Cinematic};
  var ed5=new CinematicShotEditor(new List<CameraShot>{lone},demo,duration,_=>throw new InvalidOperationException());var d5=ed5.UndoDepth;
  Require(!ed5.FitToRange(0,1000)&&!ed5.ScaleAround(0,2)&&ed5.UndoDepth==d5&&ed5.Active.Keys[0].TimeMs==5000&&ed5.LastMessage.Contains("two keys",StringComparison.Ordinal),$"A campath with one key is refused (it has no span): \"{ed5.LastMessage}\"");
  // ---- scale around a pivot
  ed.Select(shot.Id);ed.FitToRange(100000,140000);Require(Times().SequenceEqual([100000L,105000,120000,140000]),"Back at 100, 105, 120, 140 s");
  depth=ed.UndoDepth;var preScale=Json(ed.Shots);
  Require(ed.ScaleAround(110000,0.5)&&Times().SequenceEqual([105000L,107500,115000,125000])&&Intact()&&ed.UndoDepth==depth+1,$"Scale ×0.5 around 110 s halves every distance to the pivot: {string.Join(",",Times())}");stats["ScaleMessage"]=ed.LastMessage;
  Require(ed.LastMessage.Contains("scaled",StringComparison.OrdinalIgnoreCase),$"Status: \"{ed.LastMessage}\"");
  ed.Undo();Require(Json(ed.Shots)==preScale,"Undo restores the times before the scale");
  Require(ed.ScaleAround(110000,2)&&Times().SequenceEqual([90000L,100000,130000,170000])&&Intact(),$"Scale ×2 around 110 s doubles every distance to the pivot (keys on both sides): {string.Join(",",Times())}");ed.Undo();
  Require(ed.ScaleAround(0,1.5)&&Times().SequenceEqual([150000L,157500,180000,210000]),$"Scale ×1.5 around 0 s (pivot before every key): {string.Join(",",Times())}");ed.Undo();
  depth=ed.UndoDepth;
  Require(!ed.ScaleAround(110000,1)&&ed.UndoDepth==depth&&Json(ed.Shots)==preScale,$"Scale ×1 changes nothing and adds no undo step: \"{ed.LastMessage}\"");
  foreach(var bad in new[]{0,-1,double.NaN,double.PositiveInfinity,0.001,1000})Require(!ed.ScaleAround(110000,bad)&&ed.UndoDepth==depth&&Json(ed.Shots)==preScale,$"Factor {bad} is refused without an edit: \"{ed.LastMessage}\"");
  Require(!ed.ScaleAround(0,10)&&ed.UndoDepth==depth&&Json(ed.Shots)==preScale&&ed.LastMessage.Contains("outside",StringComparison.Ordinal),$"A scale that pushes a key past the match end is refused rather than clamped: \"{ed.LastMessage}\"");
  Require(!ed.ScaleAround(990000,10)&&ed.UndoDepth==depth&&Json(ed.Shots)==preScale,"A scale that pushes a key before 0 s is refused rather than clamped");
  Require(!ed.ScaleAround(-5,2)&&!ed.ScaleAround(duration+1,2)&&ed.UndoDepth==depth,"A pivot outside the match is refused");
  // rounding at x.5 ms and collisions under heavy compression stay strictly increasing
  var odd=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Odd",DemoId=demo,Keys=[K(1001,p1),K(1003,p2),K(1005,p3),K(3001,p4)],Interpolation=CameraInterpolation.Linear};
  var ed6=new CinematicShotEditor(new List<CameraShot>{odd},demo,duration,_=>throw new InvalidOperationException());
  Require(ed6.ScaleAround(0,0.01)&&Increasing(ed6.Active.Keys.Select(k=>k.TimeMs).ToArray())&&ed6.Active.Keys[0].TimeMs==10&&ed6.Active.Keys[^1].TimeMs==30,$"Scale ×0.01 rounds and nudges colliding keys 1 ms apart in order: {string.Join(",",ed6.Active.Keys.Select(k=>k.TimeMs))}");
  // the result always passes the strict project rule
  CameraMath.ValidateDraft(ed.Active,duration);
  Require(ed.Active.Keys.Count>=2&&Increasing(Times()),"The retimed campath passes CameraMath validation (strictly increasing, within the match)");
  // ---- the dialog's factor text
  var parse=new (string Text,double? Value)[]{("2",2),("0.5",0.5),(" 1.25 ",1.25),("1,5",1.5),("2x",2),("2 ×",2),("×0.75",0.75),("50%",0.5),("150 %",1.5),("",null),("abc",null),("x",null),("1e400",null)};
  foreach(var (text,value) in parse){var got=CinematicShotEditor.ParseScaleFactor(text);Require(got==value,$"The factor text \"{text}\" reads as {(value?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"nothing")} (got {got?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"nothing"})");}
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Fit campath check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var match=w.MatchForChecks;var ed=w.Editor;ContextMenu? captured=null;w.ContextMenuForChecks=m=>captured=m;
   w.SelectTab(0);w.SelectPlayer(match.RecordingPlayer>=0?match.RecordingPlayer:0);
   var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,0,75);var p3=new CameraPose(1800,-300,420,80,-2,0,70);
   w.SetFreePoseForChecks(p1);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(p2);w.SeekTo(464000);w.AddKey();w.SetFreePoseForChecks(p3);w.SeekTo(466000);w.AddKey();
   long[] Times()=>ed.Active.Keys.Select(k=>k.TimeMs).ToArray();var ids=ed.Active.Keys.Select(k=>k.Id).ToArray();
   Require(Times().SequenceEqual([462000L,464000,466000]),"Three keys at 462, 464 and 466 s");
   w.Timeline.SetWorkArea(new ReplayWorkArea(470000,476000),true);Require(w.Timeline.WorkArea==new ReplayWorkArea(470000,476000),$"Work area 470-476 s (have {w.Timeline.WorkArea}, timeline {w.Timeline.Min}-{w.Timeline.Max})");
   async Task Shot(string name){w.Timeline.Fit(458000,480000);w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);var png=Path.Combine(root,name);await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),"Screenshot "+name);}
   await Shot("studio-fit-before.png");
   MenuItem Item(ContextMenu m,string header)=>m.Items.OfType<MenuItem>().SingleOrDefault(x=>(x.Header as string)==header)??throw new InvalidOperationException("Menu item missing: "+header+" (have: "+string.Join(", ",m.Items.OfType<MenuItem>().Select(i=>i.Header))+")");
   void Invoke(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
   ContextMenu RowMenu(){captured=null;var row=(UIElement)w.CampathRowsForChecks.Children[ed.ActiveIndex];row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){RoutedEvent=UIElement.MouseRightButtonUpEvent});return captured??throw new InvalidOperationException("No campath row menu");}
   ContextMenu OptionsMenu(){captured=null;var b=Find<Button>(w).Single(x=>x.Name=="CampathOptions");b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));return captured??throw new InvalidOperationException("No Campath options menu");}
   // ---- both menus list the two entries next to the existing ones
   var row=RowMenu();var rowHeaders=row.Items.OfType<MenuItem>().Select(m=>m.Header as string ?? "").ToArray();stats["RowMenu"]=rowHeaders;
   Require(new[]{"Rename…","Duplicate","Delete",FitHeader,ScaleHeader}.All(rowHeaders.Contains),$"Right-clicking the campath row lists Rename, Duplicate, Delete, {FitHeader} and {ScaleHeader}: {string.Join(" | ",rowHeaders)}");
   Require(Item(row,FitHeader).IsEnabled&&Item(row,ScaleHeader).IsEnabled&&(Item(row,FitHeader).ToolTip as string ?? "").Contains("work area",StringComparison.Ordinal)&&(Item(row,ScaleHeader).ToolTip as string ?? "").Length>0,"Both entries are enabled for a campath with keys and carry tooltips");
   var opts=OptionsMenu();var optHeaders=opts.Items.OfType<MenuItem>().Select(m=>m.Header as string ?? "").ToArray();stats["OptionsMenu"]=optHeaders;
   Require(new[]{"New campath","Duplicate","Rename…","Delete",FitHeader,ScaleHeader}.All(optHeaders.Contains),$"The Campath options button lists the same two entries: {string.Join(" | ",optHeaders)}");
   // ---- fit to the work area from the row menu
   var depth=ed.UndoDepth;var steps=w.UndoStepsForChecks;var beforeFit=Json(ed.Active);w.SeekTo(480000);
   Invoke(Item(RowMenu(),FitHeader));
   Require(Times().SequenceEqual([470000L,473000,476000])&&ed.Active.Keys.Select(k=>k.Id).SequenceEqual(ids),$"Fit campath to work area moves keys 462-466 s onto 470-476 s in order: {string.Join(",",Times())}");
   Require(ed.UndoDepth==depth+1&&w.UndoStepsForChecks==steps+1&&w.TimeMs==480000&&w.StatusText.Contains("fitted",StringComparison.OrdinalIgnoreCase),$"It is one undo step, the playhead stays, the status says so: \"{w.StatusText}\"");stats["StudioFitStatus"]=w.StatusText;
   Require(w.Timeline.KeyTimesForChecks.SequenceEqual(Times()),"The timeline's key row shows the new key times");
   await Shot("studio-fit-after.png");
   var afterFit=Json(ed.Active);w.Dispatch(Undo);Require(Json(ed.Active)==beforeFit,"Undo (Ctrl+Z) restores 462, 464, 466 s");w.Dispatch(Redo);Require(Json(ed.Active)==afterFit,"Redo fits again");
   // ---- scale around the playhead from the options menu, through the factor dialog
   string? asked=null;string? answer="0.5";w.PromptForChecks=(title,label,value)=>{asked=title+" | "+label+" | "+value;return answer;};
   w.SeekTo(473000);depth=ed.UndoDepth;Invoke(Item(OptionsMenu(),ScaleHeader));
   Require(Times().SequenceEqual([471500L,473000,474500])&&ed.UndoDepth==depth+1&&w.TimeMs==473000,$"Scale ×0.5 around the playhead at 473 s gives 471.5, 473, 474.5 s in one undo step: {string.Join(",",Times())}");
   Require(asked is not null&&asked.Contains("Scale campath",StringComparison.Ordinal)&&asked.Contains(TimelineInk.Clock(473000),StringComparison.Ordinal)&&asked.EndsWith("| 1",StringComparison.Ordinal),$"The dialog names the playhead time and starts at 1: \"{asked}\"");stats["ScalePrompt"]=asked;stats["StudioScaleStatus"]=w.StatusText;
   var scaled=Json(ed.Active);depth=ed.UndoDepth;
   answer=null;Invoke(Item(RowMenu(),ScaleHeader));Require(Json(ed.Active)==scaled&&ed.UndoDepth==depth,"Cancelling the dialog changes nothing");
   answer="fast";Invoke(Item(RowMenu(),ScaleHeader));Require(Json(ed.Active)==scaled&&ed.UndoDepth==depth&&w.StatusText.Contains("factor",StringComparison.OrdinalIgnoreCase),$"A factor that is not a number changes nothing and says why: \"{w.StatusText}\"");
   answer="200%";Invoke(Item(RowMenu(),ScaleHeader));Require(Times().SequenceEqual([470000L,473000,476000])&&ed.UndoDepth==depth+1,$"200% around 473 s doubles the gaps again: {string.Join(",",Times())}");
   w.Dispatch(Undo);Require(Json(ed.Active)==scaled,"Undo restores the ×0.5 times");w.Dispatch(Undo);Require(Json(ed.Active)==afterFit,"A second undo restores the fitted times");
   // ---- a campath with fewer than two keys: both entries are disabled
   ed.NewShot("Empty");var empty=RowMenu();Require(!Item(empty,FitHeader).IsEnabled&&!Item(empty,ScaleHeader).IsEnabled,"For a campath without two keys both entries are disabled in the row menu");
   var emptyOpts=OptionsMenu();emptyOpts.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent,emptyOpts));Require(!Item(emptyOpts,FitHeader).IsEnabled&&!Item(emptyOpts,ScaleHeader).IsEnabled,"… and in the Campath options menu");
   w.PromptForChecks=null;Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
