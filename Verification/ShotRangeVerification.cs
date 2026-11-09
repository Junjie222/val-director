using System.Text.Json;
using System.Windows;
namespace ValorantMvm;
// --verify-shot-range <new-dir>: a Shot render runs from the first to the last campath key (the last key's own frame included);
// a Player POV render, and a campath with fewer than two keys, keep the work area. Real off-screen Studio and one short movie.
static class ShotRangeVerification
{
 internal static async Task RunAsync(string root)
 {
  if(File.Exists(root)||Directory.Exists(root))throw new IOException("Shot range verification needs a new output directory.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Shot range verification requires MVM_OFFSCREEN=1.");Directory.CreateDirectory(root);
  var checks=new List<string>();string? failure=null;StudioWindow? window=null;long[] frames=[];
  void Check(bool okay,string name){if(!okay)throw new InvalidDataException(name);checks.Add(name);}
  try
  {
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keys");RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.RestoreComposition(new());RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.CustomFrameRate="30";RenderSettings.Video=true;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Shot range check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);window=w;
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();await PlayerVisibilityVerification.Settle(w);await PlayerVisibilityVerification.Settle(w);
   Check(w.GpuFailure is null&&w.Gpu.RenderCallbacks>=2,"The real studio presents off-screen GPU frames");
   StudioWindow.ShotRangeFromKeys=true;w.Timeline.SetWorkArea(new(539000,541000),true);
   Check(w.Editor.Active.Keys.Count==0&&w.SequenceRange(true)==(539000,541000)&&w.SequenceRange(false)==(539000,541000),"With no campath keys, Shot and Player renders both take the work area");
   w.SelectTab(0);w.SeekTo(540000);var pose=w.FreePose;w.Editor.Capture(540000,pose,0);
   Check(w.Editor.Active.Keys.Count==1&&w.SequenceRange(true)==(539000,541000),"A single key leaves the Shot render on the work area");
   w.Editor.Capture(540100,pose with{X=pose.X+20,Yaw=pose.Yaw+2},0);
   Check(w.SequenceRange(true)==(540000,540101),"Two keys: the Shot render runs from the first key to the last key, whose own frame is included");
   Check(w.SequenceRange(false)==(539000,541000)&&w.Project.WorkArea==new ReplayWorkArea(539000,541000),"The Player POV render keeps the work area, and the work area itself is unchanged");
   StudioWindow.ShotRangeFromKeys=false;Check(w.SequenceRange(true)==(539000,541000),"With the rule switched off (MVM_SHOT_RANGE_WORK_AREA=1) a Shot render takes the work area again");StudioWindow.ShotRangeFromKeys=true;
   w.SetCompositionForChecks(new());RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.Video=true;RenderSettings.Speed=1;RenderSettings.CustomFrameRate="30";var movie=await w.RenderSequenceAsync(true,false).WaitAsync(TimeSpan.FromMinutes(3));Check(movie is not null&&File.Exists(movie),"A Shot movie renders");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(movie!+".json")))
   {
    var p=proof.RootElement;frames=p.GetProperty("FrameTimesMs").EnumerateArray().Select(x=>x.GetInt64()).ToArray();
    Check(p.GetProperty("Camera").GetString()=="shot"&&p.GetProperty("StartMs").GetInt64()==540000&&frames.SequenceEqual([540000L,540033L,540066L,540100L]),"The movie's proof records frames from the first key through the last key at 30 fps, not from the work area's start");
   }
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   if(window is { } w){w.StopPlayback();w.AbortOpen();}Keybinds.StorageFolder=null;
   NativeStage.WriteAtomicFile(Path.Combine(root,"shot-range-verification.json"),s=>JsonSerializer.Serialize(s,new{Passed=failure is null,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(ShotRangeVerification).Assembly.Location),Checks=checks,FrameTimesMs=frames,Scope="Off-screen Studio on the bundled replay: the render range rule and one short raster movie. The Render dialog's text and hands-on use are not exercised."},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
