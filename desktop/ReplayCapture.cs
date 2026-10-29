using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
static class ReplayCapture
{
 public static async Task RunAsync(string replay,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");
  Directory.CreateDirectory(root);var window=await ReplayViewerLauncher.CreateAsync(replay);
  try
  {
   foreach(var size in new[]{new Size(1280,840),new Size(900,640)})
   {
    var c=(FrameworkElement)window.Content;c.Measure(size);c.Arrange(new Rect(size));c.UpdateLayout();
    var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(c);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
    using var output=new FileStream(Path.Combine(root,$"replay-viewer-offscreen-{size.Width:0}.png"),FileMode.CreateNew,FileAccess.Write);png.Save(output);
   }
   var kind="Actual initial WPF viewer rendered offscreen; no physical screen claim";var block="";
   if(Process.GetProcesses().Any(p=>p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))block="Native window capture skipped because VALORANT is running.";
   else
   {
    window.Show();await Task.Delay(150);window.UpdateLayout();
    try{kind=NativeWindowCapture.Save(window,Path.Combine(root,"replay-viewer-native.png"));}catch(Exception error){block=error.Message;}
   }
   File.WriteAllText(Path.Combine(root,"capture.json"),JsonSerializer.Serialize(new{Screenshot=kind,NativeScreenshotBlock=block,DefaultLauncher=ReplayViewerLauncher.BundledReplay,InitialFrame=window.CurrentReplayFrame,window.IsPlaying,SceneSha256=ReplayClip.ExpectedSceneSha256,CompleteReplay=false,PhysicalInputAndDialogsVerified=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
