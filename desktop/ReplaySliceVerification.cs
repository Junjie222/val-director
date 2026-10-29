using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
namespace ValorantMvm;
static class ReplaySliceVerification
{
 public static void CheckSupport(string scenePath,string report)
 {
  if(File.Exists(report))throw new IOException("Report must be new.");var scene=GltfScene.Load(scenePath,100);
  if(typeof(GltfScene).GetProperty("ReplayBoltModel") is null)throw new Exception("Failed: recorded bolt state cannot update scene geometry");
  File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=true,scene.TriangleCount,scene.TexturedMaterials}));
 }
 static void Click(NativeStageWindow w,string n)=>((Button)w.FindName(n)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static byte[] Pixels(BitmapSource b){var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
 static void Save(BitmapSource b,string p){var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(p,FileMode.CreateNew,FileAccess.Write);png.Save(s);}
 public static async Task RunAsync(string raw,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Replay verification output must be new.");Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool x,string s){if(!x)throw new Exception("Failed: "+s);checks.Add(s);}
  var rawHash=ProjectSession.Hash(raw);var clip=await ReplayClip.OpenReplayAsync(raw);Check(clip.SampleCount==996&&clip.StartMs==46927&&clip.EndMs==54701,"Actual owned replay binds to 996 observed movement samples and an explicit supported interval");
  Check(!clip.Seek(50122).BoltPresent&&clip.Seek(50123).BoltPresent,"Bolt geometry is absent before the recorded spawn and present at its replay-time boundary");
  Check(clip.Seek(50840).Magazine==8&&!clip.Seek(50840).ShotOccurred&&clip.Seek(50841).Magazine==7&&clip.Seek(50841).ShotOccurred,"Ammo and recorded firing state update at 50.841 s");
  Check(clip.Seek(50856).BoltPresent&&!clip.Seek(50857).BoltPresent,"Bolt removal follows the recorded actor-close boundary at 50.857 s");
  var expected=new CameraPose(5952.99,4152.73,417.42850426007453,111.9012451171875,-13.524169921875,0,103);Check(clip.Seek(50834).Camera==expected,"Observed 50.834 s movement reproduces the verified native camera mapping with explicit approximate eye/lens");
  var point=clip.Seek(49876);clip.Seek(clip.EndMs);clip.Seek(clip.StartMs);Check(clip.Seek(49876)==point,"Random forward/backward seeks reconstruct identical motion and event state");
  foreach(var outside in new[]{46926L,54702L}){var refused=false;try{clip.Seek(outside);}catch(InvalidDataException){refused=true;}Check(refused,"Unsupported replay time refused: "+outside);}
  var window=await ReplayViewerLauncher.CreateAsync(raw);
  try
  {
   Check(window.Stage.HasViewmodel&&window.CurrentReplayFrame?.TimeMs==clip.StartMs&&!window.IsPlaying,"Opening the replay starts the first-person viewer at the first supported sample, paused");
   Check(((Button)window.FindName("PlayPath")).Content.ToString()=="Play replay"&&((Button)window.FindName("OpenReplay")).IsEnabled,"Replay open/play actions are directly available in the approved viewer");
   var slider=(Slider)window.FindName("SceneTimeline");Check(slider.Minimum==46927&&slider.Maximum==54701,"The single viewer timeline uses actual replay milliseconds and only the validated interval");
   Check(!((Button)window.FindName("CaptureKey")).IsEnabled&&!window.ProcessMovementKey(System.Windows.Input.Key.W,null,System.Windows.Input.ModifierKeys.None),"Replay POV cannot silently switch to free camera or authored camera keys");
   slider.Value=49505;var a=Pixels(window.Stage.RenderCleanFrame(640,360));var pose=window.Stage.CurrentPose;slider.Value=50834;var b=Pixels(window.Stage.RenderCleanFrame(640,360));Check(pose!=window.Stage.CurrentPose&&!a.SequenceEqual(b),"Scrubbing real recorded movement changes both camera pose and actual textured geometry pixels");
   slider.Value=50122;Check(!window.Stage.ReplayBoltVisible,"Native scene hides the bolt before spawn");slider.Value=50123;Check(window.Stage.ReplayBoltVisible,"Native scene displays the recorded spawned bolt");slider.Value=50857;Check(!window.Stage.ReplayBoltVisible,"Native scene removes the closed bolt");
   var f=clip.Seek(50834);window.Stage.SetReplayFrame(f);var visible=Pixels(window.Stage.RenderCleanFrame(1280,720));window.Stage.SetReplayFrame(f with{BoltPresent=false});Check(!visible.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Recorded bolt visibility changes actual scene pixels with camera pose held fixed");
   slider.Value=49876;var same=Pixels(window.Stage.RenderCleanFrame(640,360));slider.Value=52000;slider.Value=49876;Check(same.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Repeated native random scrubs produce byte-identical geometry pixels");
   slider.Value=50770;Click(window,"PlayPath");await Task.Delay(160);Click(window,"PausePath");var paused=window.Stage.TimeMs;Check(paused>50770&&!window.IsPlaying&&window.CurrentReplayFrame==clip.Seek(paused),"Play advances real replay motion/state and Pause retains the sampled state");await Task.Delay(80);Check(window.Stage.TimeMs==paused,"Paused replay clock does not advance");Click(window,"PlayPath");await Task.Delay(90);Click(window,"PausePath");Check(window.Stage.TimeMs>paused,"Unpause resumes from the retained replay time");
   slider.Value=clip.EndMs-20;Click(window,"PlayPath");await Task.Delay(100);Check(window.Stage.TimeMs==clip.EndMs&&!window.IsPlaying,"Playback pauses at the supported slice end");
   slider.Value=50834;var before=window.CurrentReplayFrame;var invalid=Path.Combine(root,"synthetic-unsupported-replay.vrf");File.WriteAllText(invalid,"synthetic wrong-replay rejection fixture");Check(await window.OpenReplayAsync(invalid,false) is null&&window.CurrentReplayFrame==before,"Opening an unsupported replay gives an error and preserves the current valid POV");Check(await window.OpenReplayAsync(Path.Combine(root,"missing.vrf"),false) is null&&window.CurrentReplayFrame==before,"Opening a missing replay preserves the current valid POV");
   var repeated=await ReplayViewerLauncher.CreateAsync(raw);try{Check(repeated.CurrentReplayFrame==clip.Seek(clip.StartMs),"Repeated load starts at the same deterministic first-person replay state");}finally{repeated.Close();}
   var c=(FrameworkElement)window.Content;c.Measure(new Size(1280,840));c.Arrange(new Rect(0,0,1280,840));c.UpdateLayout();var screenshot=new RenderTargetBitmap(1280,840,96,96,PixelFormats.Pbgra32);screenshot.Render(c);Save(screenshot,Path.Combine(root,"replay-viewer-offscreen.png"));
   var nativeKind="Actual WPF controls rendered offscreen";var nativeBlock="";if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)nativeBlock="Native window capture skipped because VALORANT is running.";else{window.Show();await Task.Delay(150);try{nativeKind=NativeWindowCapture.Save(window,Path.Combine(root,"replay-viewer-native.png"));}catch(Exception e){nativeBlock=e.Message;}}
   var output=Path.Combine(root,"replay-export");var repeat=Path.Combine(root,"replay-export-repeat");await ReplaySequenceExport.RunAsync(clip,output,2);await ReplaySequenceExport.RunAsync(clip,repeat,2);
   using(var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"proof.json")))){var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();Check(frames.Length==17&&frames[0].GetProperty("ReplayTimeMs").GetInt64()==46927&&frames[^1].GetProperty("ReplayTimeMs").GetInt64()==54701,"Replay export covers actual supported replay time, including both endpoints");Check(frames.Any(x=>x.GetProperty("State").GetProperty("BoltPresent").GetBoolean())&&frames.Any(x=>x.GetProperty("State").GetProperty("Magazine").GetInt32()==7),"Exported replay proof includes recorded spawned-bolt and post-shot ammo states");}
   Check(Directory.GetFiles(output,"frame-*.png").All(p=>ProjectSession.Hash(p)==ProjectSession.Hash(Path.Combine(repeat,Path.GetFileName(p)))),"Repeated real replay exports are byte-identical");
   var denied=false;try{await ReplaySequenceExport.RunAsync(clip,output,2);}catch(IOException){denied=true;}Check(denied,"Replay export refuses to overwrite existing output");Check(ProjectSession.Hash(raw)==rawHash,"Original owned replay remains unchanged");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,SourceReplaySha256=rawHash,SourceClipSha256=ReplayClip.ExpectedClipSha256,SceneSha256=ReplayClip.ExpectedSceneSha256,MotionSamples=996,ReplayStartMs=46927,ReplayEndMs=54701,ActualStatePlayback=true,CompleteReplay=false,AnimationPhaseRecovered=false,CompleteMaterials=false,NativeScreenshot=nativeKind,NativeScreenshotBlock=nativeBlock,PhysicalInputAndDialogsVerified=false,ExportsFps=2,ExportFrames=17},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
