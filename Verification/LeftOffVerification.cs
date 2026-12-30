using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-left-off <new-dir> [replay.vrf]: the real studio off-screen. Closing a project leaves the view it was closed on as its picture
// (no save in between), and the map's own picture is made once, without players.
static class LeftOffVerification
{
 static byte[] Pixels(string file,out int width,out int height)
 {
  using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);var image=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
  width=image.PixelWidth;height=image.PixelHeight;var px=new byte[width*height*4];image.CopyPixels(px,width*4,0);return px;
 }
 static double Difference(byte[] a,byte[] b){if(a.Length!=b.Length)return 255;long sum=0;for(var i=0;i<a.Length;i++)sum+=Math.Abs(a[i]-b[i]);return sum/(double)a.Length;}
 public static async Task RunAsync(string root,string? replay)
 {
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");if(Directory.Exists(root)||File.Exists(root))throw new IOException("Left-off verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object?>();string? failure=null;void Check(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var file=replay??ReplayViewerLauncher.BundledReplay;MapPictures.Folder=Path.Combine(root,"map-pictures");StudioWindow.LeavePictureForChecks=true;StudioWindow? w=null;
  try
  {
   var store=new CineProjectStore(Path.Combine(root,"Projects"),Path.Combine(root,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(root,"keybinds");Keybinds.Load();
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Left off",file);var picture=session.ThumbnailPath;
   w=await StudioLauncher.CreateAsync(file,store,session);w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);Check(w.Gpu.RenderCallbacks>=2&&w.GpuFailure is null,"The studio draws off-screen");
   w.EnsureProjectThumbnail();for(var i=0;i<200&&!File.Exists(picture);i++)await Task.Delay(50);Check(File.Exists(picture),"A project without a picture gets one when it opens");var first=Pixels(picture,out _,out _);
   var match=w.MatchForChecks;var map=MapPictures.PathOf(w.Replay.MapName)!;await w.EnsureMapPictureAsync().WaitAsync(TimeSpan.FromSeconds(60));Check(File.Exists(map),"The map gets its own picture");
   var px=Pixels(map,out var mw,out var mh);Check(mw==MapPictures.Width&&mh==MapPictures.Height,"The map picture has its full size");var levels=new HashSet<int>();for(var i=0;i<px.Length;i+=4*97)levels.Add(px[i]>>3<<10|px[i+1]>>3<<5|px[i+2]>>3);stats["MapColours"]=levels.Count;Check(levels.Count>=60,"The map picture shows a scene, not one flat colour");
   Check(!MapPictures.Missing(map)&&MapPictures.Missing(map+".none"),"A map that has its picture is not drawn again");
   // Fly somewhere else, save nothing, close: the picture is the last view.
   w.SelectTab(0);var at=w.Current!.Camera;w.SetFreePoseForChecks(at with{X=at.X+900,Z=at.Z+500,Yaw=at.Yaw>0?at.Yaw-140:at.Yaw+140,Pitch=-20});w.Refresh();await PlayerVisibilityVerification.Settle(w);
   var live=await w.Gpu.CaptureGpuPixelsAsync();var expected=CineProjectStore.Thumbnail(live.Pixels,live.Width,live.Height);var closed=new TaskCompletionSource();w.Closed+=(_,_)=>closed.TrySetResult();var clock=System.Diagnostics.Stopwatch.StartNew();
   w.Close();await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));w=null;stats["CloseMs"]=clock.ElapsedMilliseconds;var last=Pixels(picture,out _,out _);
   stats["ToLastView"]=Math.Round(Difference(last,expected),2);stats["ToFirstView"]=Math.Round(Difference(last,first),2);Check(Difference(last,expected)<4&&Difference(last,first)>8,"Closing leaves the last view as the project's picture");
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   StudioWindow.LeavePictureForChecks=false;if(w is not null){w.StopPlayback();w.AbortOpen();}
   File.WriteAllText(Path.Combine(root,"left-off-verification.json"),JsonSerializer.Serialize(new{Passed=failure is null,Failure=failure,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
  }
 }
}
