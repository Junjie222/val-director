using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-dolly <new-dir>: the studio editor (dolly pass) driven off-screen through its own routed key/mouse events and methods:
// whole-match time, both camera tabs, player switching, mouse-3 keys during playback, Space up / tilt flight, play cinematic,
// stills (with and without the crosshair), campath and player-POV sequences, and project save/reopen. Sandboxed project store.
static class DollyVerification
{
 static void Key(Window w,Key key)
 {
  var source=PresentationSource.FromVisual(w)??throw new InvalidOperationException("No presentation source.");
  w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});
 }
 static void Middle(Window w)=>w.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Middle){RoutedEvent=Mouse.PreviewMouseDownEvent});
 static (int W,int H,byte[] Px) Png(string path){using var s=File.OpenRead(path);var f=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var b=new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return(b.PixelWidth,b.PixelHeight,px);}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 internal static async Task CaptureAsync(StudioWindow window,string path)
 {
  var (px,w,h)=await window.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));var img=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4);img.Freeze();
  static UIElement? Find(Panel p){foreach(UIElement c in p.Children){if(c.GetType().Name=="GLWpfControl")return c;if(c is Panel inner&&Find(inner) is { } f)return f;}return null;}
  var surface=Find(window.Gpu)??throw new InvalidOperationException("GL surface not found.");var host=(Panel)VisualTreeHelper.GetParent(surface);var image=new Image{Source=img,Stretch=Stretch.Fill,IsHitTestVisible=false};
  Grid.SetRow(image,Grid.GetRow(surface));Grid.SetColumn(image,Grid.GetColumn(surface));Grid.SetRowSpan(image,Grid.GetRowSpan(surface));Grid.SetColumnSpan(image,Grid.GetColumnSpan(surface));host.Children.Insert(host.Children.IndexOf(surface)+1,image);
  try
  {
   var root=(FrameworkElement)window.Content;root.UpdateLayout();var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);var v=new DrawingVisual();
   using(var dc=v.RenderOpen()){dc.DrawRectangle(window.Background,null,new Rect(0,0,root.ActualWidth,root.ActualHeight));dc.DrawRectangle(new VisualBrush(root),null,new Rect(0,0,root.ActualWidth,root.ActualHeight));}
   bmp.Render(v);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var file=new FileStream(path,FileMode.CreateNew);enc.Save(file);
  }
  finally{host.Children.Remove(image);}
 }
 static async Task Settle(StudioWindow w){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Dolly verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Dolly check",ReplayViewerLauncher.BundledReplay);var savedAtCreate=File.Exists(session.PathName);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var stats=new Dictionary<string,object>();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2,"Studio editor presents GPU frames off-screen");
   Require(savedAtCreate,"A project created from the start screen is written to disk straight away");
   var match=MatchData.LoadBundled();var rec=match.RecordingPlayer;
   Require(w.Tab==0&&w.TimeMs==460000&&w.Current is {FirstPersonWeapon:false}&&w.Editor.Active.Keys.Count==0,"A new project opens in the Shot camera at 7:40 with an empty camera (no pre-placed keys)");
   w.SeekTo(200000);Require(w.TimeMs==200000&&w.Current?.TimeMs==200000,"The shot camera roams the whole match: 3:20 (formerly a gap) is shown, not snapped");
   Require(w.Timeline.Max==match.DurationMs&&!w.Timeline.AllKillsVisible&&!w.Timeline.CoverageVisible&&!w.Timeline.PlayersExpanded&&w.Timeline.VisibleKillMarksForChecks==match.Kills.Count(k=>k.Killer==rec||k.Victim==rec),"The whole-match timeline defaults to selected-player kills/deaths with detailed tracks hidden");
   w.Timeline.AllKillsVisible=true;Require(w.Timeline.KillMarksForChecks==70&&w.Timeline.MatchEventMarksForChecks==70&&w.Timeline.VisibleKillMarksForChecks==match.Kills.Count(k=>k.Killer==rec||k.Victim==rec),"Match events reveals all 70 recorded kills in a separate lane while selected-player events remain focused");w.Timeline.AllKillsVisible=false;
   w.SeekTo(460000);await Settle(w);await CaptureAsync(w,Path.Combine(root,"studio-shot-camera.png"));
   w.SelectTab(1);w.SeekTo(462000);Require(w.Tab==1&&w.Current is {FirstPersonWeapon:true,Pov:PovKind.CameraAndWeapon}&&w.Current.Player==rec,"Player camera at 7:42 shows the recording player's POV with the weapon");
   Require(w.CrosshairShown,"The crosshair shows in the player camera");
   w.SeekTo(300000);Require(w.Current==GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,rec,300000,match.PovHorizontalFov)),"Outside the validated spans the player camera uses the matching reconstructed gun only where source equipment and a model exist");
   var other=Enumerable.Range(0,match.Players.Count).First(i=>i!=rec&&match.PovKindAt(i,300000)==PovKind.CameraOnly);
   w.SelectPlayer(other);Require(w.SelectedPlayer==other&&w.Current is {Pov:PovKind.CameraOnly}&&w.Current.Player==other&&w.Current.FirstPersonWeapon==GeneralPovWeapon.Supports(w.Current.Equipment),$"Switching to {match.Players[other].Label} shows their recorded camera and supported equipped gun");
   var dead=match.Kills.First(k=>k.Victim==other&&match.RoundAt(k.TimeMs+3000)?.Number==match.RoundAt(k.TimeMs)?.Number);w.SeekTo(dead.TimeMs+3000);
   Require(w.Current?.Pov==PovKind.None&&w.BannerText.Contains("dead",StringComparison.Ordinal),"After that player's recorded death the player camera says there is no POV");
   w.SelectPlayer(rec);w.SeekTo(462000);await Settle(w);await CaptureAsync(w,Path.Combine(root,"studio-player-camera.png"));
   Key(w,System.Windows.Input.Key.Space);Require(w.IsPlaying,"Space plays in the Player camera tab");Key(w,System.Windows.Input.Key.Space);Require(!w.IsPlaying,"Space pauses in the Player camera tab");
   w.SeekTo(462000);var povPose=w.Current!.Camera;
   Middle(w);Require(w.Tab==0&&w.Editor.Active.Keys.Count==1&&Math.Abs(w.Editor.Active.Keys[0].X-povPose.X)<1&&Math.Abs(w.Editor.Active.Keys[0].Yaw-povPose.Yaw)<.01,"Mouse 3 in the Player camera starts the Shot camera from that exact view and drops key 1 there");
   w.SelectTab(1);w.SelectTab(0);Require(Math.Abs(w.FreePose.X-povPose.X)<1,"Switching tabs keeps the free camera where it was");
   Key(w,System.Windows.Input.Key.N);Require(w.IsPlaying,"N plays the replay in the Shot camera");var t0=w.TimeMs;
   await Task.Delay(400);w.HeldForChecks=a=>a==KeyAction.MoveUp;var z=w.FreePose.Z;for(var i=0;i<12;i++)w.FlyStep(.05);Require(w.FreePose.Z>z+50&&w.IsPlaying,"Holding Move up (Space) raises the free camera while the replay plays");
   w.HeldForChecks=a=>a==KeyAction.RollRight;var roll=w.FreePose.Roll;for(var i=0;i<12;i++)w.FlyStep(.05);Require(w.FreePose.Roll>roll+5,"Tilt right (C / E) rolls the camera");
   w.HeldForChecks=_=>false;for(var i=0;i<30;i++)w.FlyStep(.05);w.HeldForChecks=null;w.StopFly();
   var first=w.Editor.Active.Keys[0].TimeMs;var started=System.Diagnostics.Stopwatch.StartNew();while(w.TimeMs<=first&&started.ElapsedMilliseconds<3000)await Task.Delay(20);
   Require(w.IsPlaying&&w.TimeMs>first,$"Playback moves on within three seconds of N (at {w.TimeMs} ms, from {first} ms, after another {started.ElapsedMilliseconds} ms)");
   w.LookBy(120,0);var viewRoll=w.FreePose.Roll;Middle(w);var keys=w.Editor.Active.Keys;var made=string.Join(", ",keys.Select(k=>$"{k.TimeMs} ms roll {k.Roll:0.0}"));if(!(keys.Count==2&&keys[1].TimeMs>keys[0].TimeMs&&w.IsPlaying&&Math.Abs(keys[1].Roll-keys[0].Roll)>5))throw new InvalidOperationException($"Second key: {made}; playing {w.IsPlaying}; view roll {viewRoll:0.0}");
   Require(true,"Mouse 3 again drops key 2 later in replay time with the new tilted view, playback still running");
   Key(w,System.Windows.Input.Key.N);Require(!w.IsPlaying,"N pauses");stats["KeyTimes"]=keys.Select(k=>k.TimeMs).ToArray();stats["PlayStartMs"]=t0;
   var before=w.FreePose;Require(w.ReplayInfoText.Contains("your free camera (authored)",StringComparison.Ordinal),"The Replay panel calls the free camera authored, not recorded");
   w.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.XButton2){RoutedEvent=Mouse.PreviewMouseDownEvent});Require(w.IsPlaying&&w.FollowPath&&w.TimeMs>=keys[0].TimeMs,"Mouse 5 plays the cinematic from its first key");
   for(var i=0;i<300&&w.IsPlaying;i++)await Task.Delay(30);Require(!w.IsPlaying&&w.TimeMs==keys[^1].TimeMs,"Play cinematic stops at the last key");
   var mid=(keys[0].TimeMs+keys[1].TimeMs)/2;w.SeekTo(mid);Require(w.Current!.Camera==w.Editor.PathPose(mid)&&w.ReplayInfoText.Contains("(authored)",StringComparison.Ordinal),"While following, the view is the spline camera pose at the playhead (labelled authored)");
   Key(w,System.Windows.Input.Key.Escape);Require(!w.FollowPath&&w.FreePose==before&&w.Tab==0,"Esc stops the cinematic and gives the free camera back where it was");
   w.Dispatch(KeyAction.Undo);Require(w.Editor.Active.Keys.Count==1,"Undo removes the last key");w.Dispatch(KeyAction.Redo);Require(w.Editor.Active.Keys.Count==2,"Redo restores it");
   await Settle(w);await CaptureAsync(w,Path.Combine(root,"studio-campath.png"));
   await w.RenderStillAsync();var shotStill=w.LastRenderPath;Require(shotStill is not null&&File.Exists(shotStill)&&Png(shotStill).W==1280,"Render current frame (Shot camera) saves a 1280x720 PNG");
   w.SelectTab(1);w.SeekTo(462000);await w.RenderStillAsync(false);var plain=Png(w.LastRenderPath!);await w.RenderStillAsync(true);var withCross=Png(w.LastRenderPath!);var diff=Changed(plain.Px,withCross.Px);
   Require(diff>20&&diff<2000,$"The crosshair option burns VALORANT's default crosshair into player-view stills ({diff} changed pixels)");stats["CrosshairPixels"]=diff;
   w.SelectTab(0);var campath=await w.RenderCampathAsync();Require(campath is not null&&File.Exists(Path.Combine(campath,"proof.json")),"Render camera writes an image sequence with a complete proof");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(campath!,"proof.json")))){var n=Directory.GetFiles(campath!,"frame-*.png").Length;Require(proof.RootElement.GetProperty("Complete").GetBoolean()&&n>=2,$"Camera proof is complete ({n} frames)");stats["CampathFrames"]=n;}
   var fromShot=await w.RenderPovAsync(462000,462100,false);Require(fromShot is not null,"Player POV render runs from the Shot camera tab");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(fromShot!,"proof.json"))))Require(proof.RootElement.GetProperty("Frames").EnumerateArray().All(f=>f.GetProperty("Weapon").GetBoolean()),"Its proof records the weapon drawn on every frame");
   Require(Png(Path.Combine(fromShot!,"frame-0000.png")).Px.SequenceEqual(plain.Px),"A Player POV render started from the Shot camera is pixel-identical to the Player-camera still at 7:42 (weapon drawn)");
   w.SelectTab(1);w.SelectPlayer(other);var job=w.RenderPovAsync(300000,301000,true);w.SelectPlayer(rec);w.SelectTab(0);w.SeekTo(10000);
   Require(w.IsRendering&&w.SelectedPlayer==other&&w.Tab==1,"While a render runs, clicking another player, tab or time is ignored");
   var pov=await job;Require(pov is not null&&Directory.GetFiles(pov,"frame-*.png").Length==25,"Player POV sequence renders 25 frames for 1 s at 24 fps for another player");
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(pov!,"proof.json")))){var r=proof.RootElement;Require(r.GetProperty("Player").GetString()==match.Players[other].Label&&r.GetProperty("Frames").EnumerateArray().All(f=>f.GetProperty("Weapon").GetBoolean()==GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,other,f.GetProperty("TimeMs").GetInt64(),match.PovHorizontalFov)).FirstPersonWeapon),"Its proof names that player and accurately records supported gun presentation on every frame");}
   w.SelectTab(0);w.ProgressOverlay.Begin("Rendering Camera 1","48 frames · 24 fps · 1920×1080 · path traced, High","Frame");w.ProgressOverlay.LiveClock=false;w.ProgressOverlay.Report(19,48,"Frame",TimeSpan.FromSeconds(41),TimeSpan.FromSeconds(62),null,0,0);
   await Settle(w);await CaptureAsync(w,Path.Combine(root,"studio-render-progress.png"));w.ProgressOverlay.End("check",true,false);w.ProgressOverlay.Hide();
   Key(w,System.Windows.Input.Key.Tab);Require(w.PanelsHidden&&w.FlyMode,"Tab hides the panels and enters fly mode in the Shot camera");Key(w,System.Windows.Input.Key.Tab);Require(!w.PanelsHidden&&!w.FlyMode,"Tab again brings the panels back and leaves fly mode");
   Require(w.SaveProject()&&!w.Dirty&&File.Exists(session.PathName),"Ctrl+S saves the project");
   var reopened=store.Open(session.PathName,MatchData.ExpectedDurationMs).Project;var savedShot=reopened.Shots.Single(s=>s.Id==reopened.ActiveShotId);
   Require(savedShot.Keys.Count==2&&savedShot.Interpolation==CameraInterpolation.Cinematic&&reopened.SelectedPlayer==other&&reopened.ActiveTab==CineProject.TabShot,"The reopened project has the camera (2 cinematic keys), selected player and tab");
   // Keys added in flight: the camera must not stand still for a frame at a press, and the lists catch up by themselves.
   w.Editor.NewShot("Flight");w.SeekTo(462000);w.TogglePlay();w.HeldForChecks=a=>a==KeyAction.MoveForward;w.StartFly();await Task.Delay(700);
   var drawn=w.Gpu.RenderCallbacks;var last=w.FreePose;var frames=0;var still=0;
   void OnFrame(object? s,EventArgs e){if(w.Gpu.RenderCallbacks==drawn)return;drawn=w.Gpu.RenderCallbacks;frames++;if(w.FreePose==last)still++;last=w.FreePose;}
   CompositionTarget.Rendering+=OnFrame;var atPress=true;
   try{for(var i=0;i<8;i++){Middle(w);var k=w.Editor.Active.Keys[^1];var p=w.FreePose;atPress&=w.KeyListsStaleForChecks&&w.IsPlaying&&k.X==p.X&&k.Y==p.Y&&k.Z==p.Z;await Task.Delay(260);}}finally{CompositionTarget.Rendering-=OnFrame;}
   w.HeldForChecks=_=>false;w.FlyStep(.05);w.HeldForChecks=null;w.StopFly();w.TogglePlay();stats["FlightFrames"]=frames;stats["FlightFramesStandingStill"]=still;
   Require(w.Editor.Active.Keys.Count==8&&atPress,"Eight presses in flight add eight keys, each at the camera's place at that moment, with playback still running");
   Require(frames>20&&still<=1,$"The camera keeps moving through the presses ({still} of {frames} drawn frames stood still)");
   MenuItem Option(string name)=>w.RenderOptionItems().Single(i=>i.Name==name);void Pick(string name,string label)=>Option(name).Items.OfType<MenuItem>().Single(i=>(string)i.Header==label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
   Pick("RenderMenuQuality","High");Pick("RenderMenuSize","2560 × 1440");Pick("RenderMenuRate","60 FPS");Pick("RenderMenuFormat","PNG sequence · 8-bit");Pick("RenderMenuStill","PNG · 16-bit");
   Require(RenderSettings.Quality==2&&RenderSettings.ExportWidth==2560&&RenderSettings.FrameRate==VideoFrameRate.Parse("60")&&RenderSettings.Format==ExportFormat.Png8&&RenderSettings.StillFormat==ExportFormat.Png16&&w.Dirty,"The Render menu changes quality, size, frame rate and both formats");
   Require(w.RenderOptionItems().All(i=>i.Items.OfType<MenuItem>().Count(c=>c.IsChecked)==1)&&Option("RenderMenuSize").InputGestureText=="2560 × 1440","Each render option shows the choice that is set");
   Require(w.RenderMenuForChecks.Items.OfType<MenuItem>().Count(i=>i.Name.StartsWith("RenderMenu",StringComparison.Ordinal))==5,"The Render menu lists the five options once");
   Require(!w.KeyListsStaleForChecks&&w.KeyRowsForChecks.Children.Count==8&&w.Gpu.LastCampathLinesDrawn>0,"The key list and the path in the picture show the new keys");
  }
  finally{w.Close();}
  File.WriteAllText(Path.Combine(root,"dolly-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,Scope="Off-screen studio window driven through routed key/mouse events and its own methods; physical input, the hidden cursor and on-monitor behaviour are not tested."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
