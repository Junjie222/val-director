using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
namespace ValorantMvm;
// --verify-memory-watchdog <new-dir> [cpu|studio]: the Studio warns once, without a dialog, when available physical memory runs low.
// CPU: MemoryWatchdog.Observe over the thresholds (warn below 1.5 GB, re-arm only above 2.5 GB, at most one warning per 5 minutes, unknown
// readings change nothing), the MVM_MEMORY_WATCHDOG_OFF=1 escape hatch, off-screen runs without a supplied reading staying off, the
// wording (saved / unsaved, idle / as a render starts, an unbound Save key), culture-independent GB, and a real GlobalMemoryStatusEx reading.
// Studio: the real studio off-screen with a supplied reading and clock: the 5 s idle timer reads on its own; one notification plus a status
// line when memory drops; no repeat while it stays low, after a partial recovery or within 5 minutes; a full recovery re-arms; no reading
// while a cinematic plays or a render runs; a render that starts low shows the warning on the progress card, still completes and writes
// frames byte-identical to a render started with plenty; the project bytes, unsaved flag and history never change; the escape hatch and an
// off-screen run without a supplied reading never warn. Screenshots of the idle notification and the render card.
static class MemoryWatchdogVerification
{
 const ulong GB=1UL<<30,MB=1UL<<20;
 public static async Task RunAsync(string root,string scope)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Memory watchdog verification output must be new.");
  if(scope is not ("all" or "cpu" or "studio"))throw new ArgumentException("Scope must be cpu, studio or omitted.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();var images=new List<string>();var passed=false;string? failure=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  StudioWindow? window=null;
  try
  {
   if(scope!="studio")Cpu(Require,stats);
   if(scope!="cpu"){if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");window=await Studio(root,Require,stats,images);}
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   MemoryWatchdog.EnvironmentOffForChecks=null;MemoryWatchdog.ReaderForChecks=null;MemoryWatchdog.ClockForChecks=null;
   File.WriteAllText(Path.Combine(root,"memory-watchdog-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Scope=scope,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(MemoryWatchdogVerification).Assembly.Location),Checks=checks,Stats=stats,Images=images.Select(Path.GetFileName).ToArray(),
    Limits="The Studio part supplies the memory reading and the clock (real low memory is not induced on this host); the CPU part takes one real GlobalMemoryStatusEx reading. Off-screen studio with dispatched actions; raster renders only."},new JsonSerializerOptions{WriteIndented=true}));
   if(window is not null){window.StopPlayback();window.AbortOpen();}
  }
 }
 static void Cpu(Action<bool,string> Require,Dictionary<string,object?> stats)
 {
  MemoryWatchdog.EnvironmentOffForChecks=false;
  Require(MemoryWatchdog.WarnBelow==1536*MB&&MemoryWatchdog.RearmAbove==2560*MB&&MemoryWatchdog.RearmAbove>MemoryWatchdog.WarnBelow,"Warn below 1.5 GB; re-arm only above the higher 2.5 GB");
  Require(MemoryWatchdog.MinimumGap==TimeSpan.FromMinutes(5)&&MemoryWatchdog.PollInterval==TimeSpan.FromSeconds(5),"At most one warning per 5 minutes; an idle reading every 5 s");
  // ---- the hysteresis
  var m=new MemoryWatchdog();var t=TimeSpan.Zero;bool O(ulong? a,double minutes=0){t+=TimeSpan.FromMinutes(minutes);return m.Observe(a,t);}
  Require(m.Armed&&m.Warnings==0,"A new watchdog is armed and has not warned");
  Require(!O(8*GB)&&!O(MemoryWatchdog.WarnBelow)&&m.Armed,"Plenty, and exactly 1.5 GB, do not warn");
  Require(O(MemoryWatchdog.WarnBelow-1)&&!m.Armed&&m.Warnings==1,"Just under 1.5 GB warns once and disarms");
  var repeats=0;for(var i=0;i<200;i++)if(O(i%2==0?900*MB:1200*MB,1))repeats++;Require(repeats==0&&m.Warnings==1,"200 more low readings over 200 minutes never warn again");
  Require(!O(2*GB)&&!m.Armed&&!O(1*GB,10)&&m.Warnings==1,"A partial recovery (2 GB, between the thresholds) does not re-arm: low again stays quiet");
  Require(!O(MemoryWatchdog.RearmAbove)&&!m.Armed,"Exactly 2.5 GB does not re-arm");
  Require(!O(MemoryWatchdog.RearmAbove+1)&&m.Armed&&m.Warnings==1,"Above 2.5 GB re-arms (the reading itself does not warn)");
  Require(O(1*GB,1)&&m.Warnings==2&&!m.Armed,"Low again after a full recovery warns a second time");
  var m2=new MemoryWatchdog();var t2=TimeSpan.FromHours(1);Require(m2.Observe(1*GB,t2)&&!m2.Observe(4*GB,t2+TimeSpan.FromSeconds(10))&&m2.Armed,"Warned, then recovered and re-armed 10 s later");
  Require(!m2.Observe(1*GB,t2+TimeSpan.FromMinutes(1))&&m2.Armed&&m2.Warnings==1,"Low again 1 minute after the warning stays quiet (5 minute gap) but stays armed");
  Require(!m2.Observe(1*GB,t2+TimeSpan.FromMinutes(5)-TimeSpan.FromMilliseconds(1))&&m2.Observe(1*GB,t2+TimeSpan.FromMinutes(5))&&m2.Warnings==2,"Still low once the 5 minutes are up: it warns then, once");
  var flaps=new MemoryWatchdog();var ft=TimeSpan.Zero;var flapWarnings=0;for(var i=0;i<600;i++){ft+=TimeSpan.FromSeconds(5);if(flaps.Observe(i%2==0?1*GB:3*GB,ft))flapWarnings++;}
  stats["FlappingWarningsIn50Minutes"]=flapWarnings;Require(flapWarnings==10,$"Memory flapping between 1 and 3 GB every 5 s for 50 minutes warns 10 times (once per 5 minutes), not 300: {flapWarnings}");
  var u=new MemoryWatchdog();Require(!u.Observe(null,TimeSpan.Zero)&&u.Armed&&u.Readings==0,"An unknown reading changes nothing");
  u.Observe(1*GB,TimeSpan.Zero);var readings=u.Readings;Require(!u.Observe(null,TimeSpan.FromHours(1))&&!u.Armed&&u.Readings==readings,"An unknown reading while warned changes nothing either");
  // ---- escape hatch and off-screen
  Require(MemoryWatchdog.EnvironmentOff(n=>n=="MVM_MEMORY_WATCHDOG_OFF"?"1":null)&&!MemoryWatchdog.EnvironmentOff(n=>null)&&!MemoryWatchdog.EnvironmentOff(n=>"0")&&!MemoryWatchdog.EnvironmentOff(n=>""),"MVM_MEMORY_WATCHDOG_OFF=1 (and only 1) is the escape hatch");
  MemoryWatchdog.EnvironmentOffForChecks=true;var off=new MemoryWatchdog();Require(!off.Observe(100*MB,TimeSpan.Zero)&&off.Warnings==0&&off.Armed&&!MemoryWatchdog.Enabled(false,true),"With the escape hatch set nothing ever warns");
  MemoryWatchdog.EnvironmentOffForChecks=false;Require(off.Observe(100*MB,TimeSpan.Zero),"and the same watchdog warns once it is cleared");
  Require(MemoryWatchdog.Enabled(false,false)&&MemoryWatchdog.Enabled(false,true)&&MemoryWatchdog.Enabled(true,true)&&!MemoryWatchdog.Enabled(true,false),"On for the user's studio; off-screen runs only use a reading a check supplies, so other checks never see a warning");
  // ---- wording
  string Msg(ulong a,bool render,bool unsaved,string key="Ctrl+S")=>MemoryWatchdog.Message(a,render,unsaved,key);
  var idleUnsaved=Msg(1288490189,false,true);var idleSaved=Msg(1288490189,false,false);var renderUnsaved=Msg(1288490189,true,true);var renderSaved=Msg(1288490189,true,false);
  stats["Messages"]=new[]{idleUnsaved,idleSaved,renderUnsaved,renderSaved,Msg(1*GB,false,true,"")};
  Require(idleUnsaved=="Memory is low: 1.2 GB free. Save your project now (Ctrl+S); closing other apps frees memory.","Idle, unsaved: "+idleUnsaved);
  Require(idleSaved=="Memory is low: 1.2 GB free. Your project is saved; closing other apps frees memory.","Idle, saved: "+idleSaved);
  Require(renderUnsaved=="Memory is low as this render starts: 1.2 GB free. Save your project (Ctrl+S works while rendering); the render carries on.","Render, unsaved: "+renderUnsaved);
  Require(renderSaved=="Memory is low as this render starts: 1.2 GB free. Your project is saved; the render carries on.","Render, saved: "+renderSaved);
  Require(Msg(1*GB,false,true,"").Contains("(File › Save project)",StringComparison.Ordinal),"With Save unbound it names File › Save project");
  var culture=CultureInfo.CurrentCulture;try{CultureInfo.CurrentCulture=new CultureInfo("de-DE");Require(MemoryWatchdog.Gb(1288490189)=="1.2 GB"&&MemoryWatchdog.Gb(0)=="0.0 GB","GB figures use a dot under any culture");}finally{CultureInfo.CurrentCulture=culture;}
  // ---- a real reading
  var real=HostMemory.Read();stats["HostAvailableBytes"]=real?.Available;stats["HostTotalBytes"]=real?.Total;
  Require(real is { } r&&r.Available>0&&r.Available<=r.Total&&r.Total>=2*GB,"GlobalMemoryStatusEx gives a real reading: "+(real is { } x?$"{MemoryWatchdog.Gb(x.Available)} of {MemoryWatchdog.Gb(x.Total)}":"none"));
  MemoryWatchdog.ReaderForChecks=null;Require(MemoryWatchdog.Read() is > 0,"Without a supplied reading the watchdog reads the host");
  MemoryWatchdog.ReaderForChecks=()=>123*MB;Require(MemoryWatchdog.Read()==123*MB,"A check can supply the reading");MemoryWatchdog.ReaderForChecks=null;
  var prep=AutomaticReplayImport.Resources();stats["ReplayPreparation"]=prep.CanRun?"can run":prep.Reason;Require(prep.CanRun||prep.Reason.Length>0,"Replay preparation still reads memory through the same call");
  MemoryWatchdog.EnvironmentOffForChecks=null;
 }
 static async Task<StudioWindow> Studio(string root,Action<bool,string> Require,Dictionary<string,object?> stats,List<string> images)
 {
  var reading=8*GB;var now=TimeSpan.FromHours(1);MemoryWatchdog.EnvironmentOffForChecks=false;MemoryWatchdog.ReaderForChecks=()=>reading;MemoryWatchdog.ClockForChecks=()=>now;
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");Keybinds.Load();
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Memory watchdog check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"Studio presents GPU frames off-screen");
   var wd=w.MemoryWatchdogForChecks;var ed=w.Editor;
   async Task Shot(string name,string label){w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);var png=Path.Combine(root,name);await DollyVerification.CaptureAsync(w,png);images.Add(png);Require(File.Exists(png),label);}
   // three keys for a short Shot render later; then saved, so any project change would show
   var match=w.MatchForChecks;w.SelectTab(0);w.SelectPlayer(match.RecordingPlayer>=0?match.RecordingPlayer:0);
   var p1=new CameraPose(1200,-800,350,35,-8,0,80);var p2=new CameraPose(1500,-600,380,60,-5,0,75);
   w.SetFreePoseForChecks(p1);w.SeekTo(462000);w.AddKey();w.SetFreePoseForChecks(p2);w.SeekTo(463000);w.AddKey();
   RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.Video=false;RenderSettings.Format=ExportFormat.Png8;RenderSettings.CustomFrameRate="30";RenderSettings.Speed=1;RenderSettings.TimeCurve=null;RenderSettings.Freezes=null;RenderSettings.CameraData=false;
   w.Timeline.SetWorkArea(new ReplayWorkArea(462000,462500),true);w.SeekTo(462200);w.Refresh();
   Require(w.SaveProject()&&!w.Dirty,"The project is saved first");
   byte[] Doc()=>CineProjectStore.Serialize(w.Project);var doc=Doc();var depth=ed.UndoDepth;var steps=w.UndoStepsForChecks;
   void Untouched(string when)=>Require(Doc().AsSpan().SequenceEqual(doc)&&!w.Dirty&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps,"No project change, unsaved mark or undo step "+when);
   // ---- the idle timer
   Require(w.MemoryTimerRunning&&w.MemoryTimerInterval==TimeSpan.FromSeconds(5),"The studio reads memory every 5 s while it is open");
   var r0=wd.Readings;for(var i=0;i<140&&wd.Readings==r0;i++)await Task.Delay(50);
   Require(wd.Readings>r0&&wd.Warnings==0&&w.LastMemoryWarning is null,"The timer takes a reading on its own; plenty of memory shows nothing");
   w.MemoryTickForChecks();Require(wd.Warnings==0&&!w.StatusText.Contains("Memory is low",StringComparison.Ordinal)&&!w.ToastTextForChecks.Contains("Memory is low",StringComparison.Ordinal),"8 GB free: no notification");
   // ---- low while idle: one notification and a status line
   var windows=Application.Current.Windows.Count;var owned=w.OwnedWindows.Count;reading=1288490189;var toastAt=Environment.TickCount64;w.MemoryTickForChecks();var idleText=w.LastMemoryWarning;stats["IdleWarning"]=idleText;
   Require(wd.Warnings==1&&idleText=="Memory is low: 1.2 GB free. Your project is saved; closing other apps frees memory.","Low memory while idle warns once (saved project): "+idleText);
   Require(w.StatusText==idleText&&w.ToastTextForChecks==idleText,"The warning is the status line and the viewport notification");
   await Task.Delay(300);Require(w.ToastOpacity>.9,"The notification shows (no dialog)");Require(w.OwnedWindows.Count==owned&&Application.Current.Windows.Count==windows,"No window or dialog opens");
   Untouched("from the warning");
   await Shot("1-idle-warning.png","Screenshot: the idle low-memory notification");
   for(var i=0;i<30;i++){now+=TimeSpan.FromMinutes(1);reading=(ulong)(900+i*10)*MB;w.MemoryTickForChecks();}
   Require(wd.Warnings==1&&w.LastMemoryWarning==idleText,"30 more low readings over 30 minutes add nothing");
   while(w.ToastOpacity>0&&Environment.TickCount64-toastAt<12000)await Task.Delay(50);var shown=Environment.TickCount64-toastAt;stats["NotificationVisibleMs"]=shown;
   Require(w.ToastOpacity==0&&shown>=6000&&shown<9000,$"The notification stays readable for about 6 s, then fades by itself ({shown} ms)");
   // ---- partial and full recovery
   reading=2*GB;w.MemoryTickForChecks();reading=1*GB;now+=TimeSpan.FromMinutes(10);w.MemoryTickForChecks();Require(wd.Warnings==1&&!wd.Armed,"Back to 2 GB and low again: still quiet (not above 2.5 GB)");
   reading=3*GB;w.MemoryTickForChecks();Require(wd.Armed&&wd.Warnings==1,"Above 2.5 GB re-arms");
   w.SetFreePoseForChecks(p2 with{X=1700});w.SeekTo(464000);w.AddKey();w.SeekTo(462200);Require(w.Dirty,"A new key: the project has unsaved changes");doc=Doc();depth=ed.UndoDepth;steps=w.UndoStepsForChecks;
   reading=1*GB;w.MemoryTickForChecks();var unsavedText=w.LastMemoryWarning;stats["IdleUnsavedWarning"]=unsavedText;
   Require(wd.Warnings==2&&unsavedText==$"Memory is low: 1.0 GB free. Save your project now ({Keybinds.Describe(KeyAction.Save)}); closing other apps frees memory.","Low again after recovery warns again, advising to save: "+unsavedText);
   Require(Doc().AsSpan().SequenceEqual(doc)&&w.Dirty&&ed.UndoDepth==depth&&w.UndoStepsForChecks==steps,"The warning does not save, change or mark the project");
   Require(w.SaveProject()&&!w.Dirty,"Saving still works");doc=Doc();depth=ed.UndoDepth;steps=w.UndoStepsForChecks;
   // ---- not while a cinematic plays
   reading=3*GB;w.MemoryTickForChecks();now+=TimeSpan.FromMinutes(6);reading=1*GB;
   w.TogglePlay();Require(w.IsPlaying,"Playback runs");var rp=wd.Readings;w.MemoryTickForChecks();
   Require(wd.Readings==rp&&wd.Warnings==2,"While playing it takes no reading and shows nothing");
   w.TogglePlay();Require(!w.IsPlaying,"Paused");w.MemoryTickForChecks();Require(wd.Warnings==3,"Once idle again the low reading warns");
   for(var i=0;i<40&&w.ToastOpacity<=.9;i++)await Task.Delay(25);Require(w.ToastOpacity>.9&&w.ToastTextForChecks==w.LastMemoryWarning,$"Its notification is showing as the render below starts (opacity {w.ToastOpacity:0.00}, \"{w.ToastTextForChecks}\")");
   // ---- a render that starts low: warned on the card, never blocked, same frames
   reading=3*GB;w.MemoryTickForChecks();now+=TimeSpan.FromMinutes(6);reading=1288490189;Require(wd.Armed,"Re-armed before the render");
   w.SeekTo(462200);w.Refresh();doc=Doc();var renderLow=w.RenderSequenceAsync(true,false);
   Require(w.IsRendering&&wd.Warnings==4,"The render starts and the low reading warns as it starts");
   Require(w.ToastOpacity==0,"A memory notification still showing as a render starts is cleared, so it never sits over the render card");
   var renderText=w.ProgressOverlay.NoteForChecks;stats["RenderWarning"]=renderText;
   Require(renderText=="Memory is low as this render starts: 1.2 GB free. Your project is saved; the render carries on."&&w.LastMemoryWarning==renderText&&w.StatusText==renderText,"The render card and the status line carry the warning: "+renderText);
   var rr=wd.Readings;for(var i=0;i<5;i++){now+=TimeSpan.FromMinutes(6);reading=3*GB;w.MemoryTickForChecks();reading=1*GB;w.MemoryTickForChecks();}
   Require(wd.Readings==rr&&wd.Warnings==4,"While the render runs the timer takes no reading");
   for(var i=0;i<40&&w.IsRendering&&!w.ProgressOverlay.CardSettledForChecks;i++)await Task.Delay(25);
   var cardPng=Path.Combine(root,"2-render-card-warning.png");if(w.IsRendering){await DollyVerification.CaptureAsync(w,cardPng);images.Add(cardPng);}stats["RenderCardCapturedWhileRunning"]=File.Exists(cardPng);
   var outLow=await renderLow.WaitAsync(TimeSpan.FromMinutes(5));
   Require(outLow is not null&&Directory.Exists(outLow)&&File.Exists(Path.Combine(outLow,"proof.json"))&&!w.IsRendering,"The render completes: the warning never stops it ("+w.StatusText+")");
   if(!File.Exists(cardPng)){await DollyVerification.CaptureAsync(w,cardPng);images.Add(cardPng);}Require(File.Exists(cardPng),"Screenshot: the render card with the warning");
   Require(Doc().AsSpan().SequenceEqual(doc)&&!w.Dirty,"No project change from the render-start warning");
   reading=8*GB;now+=TimeSpan.FromMinutes(6);w.MemoryTickForChecks();Require(wd.Armed,"Plenty again");
   var outHigh=await w.RenderSequenceAsync(true,false).WaitAsync(TimeSpan.FromMinutes(5));Require(outHigh is not null&&Directory.Exists(outHigh)&&wd.Warnings==4&&w.ProgressOverlay.NoteForChecks is null,"A render started with plenty shows no warning; the card's note is cleared");
   string H(string f)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));var fa=Directory.GetFiles(outLow!,"frame-*.png").Order(StringComparer.Ordinal).ToArray();var fb=Directory.GetFiles(outHigh!,"frame-*.png").Order(StringComparer.Ordinal).ToArray();
   var differ=fa.Zip(fb).Count(p=>H(p.First)!=H(p.Second));stats["Frames"]=fa.Length;stats["FramesDiffering"]=differ;
   Require(fa.Length==15&&fb.Length==15&&differ==0,$"The render started low wrote the same 15 frames, byte-identical to the one started with plenty ({differ} differ)");
   // ---- escape hatch, and an off-screen run without a supplied reading
   MemoryWatchdog.EnvironmentOffForChecks=true;reading=500*MB;now+=TimeSpan.FromMinutes(10);var ro=wd.Readings;w.MemoryTickForChecks();
   Require(wd.Warnings==4&&wd.Readings==ro,"MVM_MEMORY_WATCHDOG_OFF=1: no reading, no warning");MemoryWatchdog.EnvironmentOffForChecks=false;
   MemoryWatchdog.ReaderForChecks=null;w.MemoryTickForChecks();Require(wd.Warnings==4&&wd.Readings==ro,"Off-screen without a supplied reading the watchdog stays off");
   MemoryWatchdog.ReaderForChecks=()=>reading;w.MemoryTickForChecks();Require(wd.Warnings==5,"With the reading back it warns again");
   stats["Warnings"]=wd.Warnings;stats["Readings"]=wd.Readings;
   Keybinds.StorageFolder=null;return w;
  }
  catch{w.StopPlayback();w.AbortOpen();throw;}
 }
}
