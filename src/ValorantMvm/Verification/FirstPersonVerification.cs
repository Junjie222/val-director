using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
static class FirstPersonVerification
{
 static void Click(NativeStageWindow w,string n)=>((Button)w.FindName(n)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static byte[] Pixels(BitmapSource b){var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
 static byte[] Png(BitmapSource b){var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new MemoryStream();e.Save(s);return s.ToArray();}
 public static async Task RunAsync(string manifest,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("First-person evidence output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool x,string label){if(!x)throw new Exception("Failed: "+label);checks.Add(label);}
  var source=ProjectSession.Open(manifest);var before=ProjectSession.Hash(manifest);var sceneBefore=ProjectSession.Hash(source.ResolveScene());
  var copy=Path.Combine(root,"editable-project");Directory.CreateDirectory(copy);foreach(var folder in new[]{"media","scenes"}){Directory.CreateDirectory(Path.Combine(copy,folder));foreach(var f in Directory.GetFiles(Path.Combine(source.Root,folder)))File.Copy(f,Path.Combine(copy,folder,Path.GetFileName(f)));}
  var editable=Path.Combine(copy,Path.GetFileName(manifest));File.Copy(manifest,editable);var project=ProjectSession.Open(editable);var scene=await project.LoadImportedSceneAsync();
  Check(scene.TriangleCount==36468&&scene.CameraRelativeTriangleCount==17393&&scene.CameraRelativeModel.Children.Count==3,"Actual recovered 17393-triangle arms/weapon are distinct from 19075 world triangles");
  Check(scene.ScopeNote.Contains("Approximate")&&scene.ScopeNote.Contains("cosmetics missing")&&scene.ScopeNote.Contains("asset fire frame 6"),"Approximate static pose, eye/lens and missing cosmetics remain explicit");
  var oldScenePath=Path.Combine(source.Root,"baseline-world.glb");var old=GltfScene.Load(oldScenePath,100);
  Check(scene.Bounds==old.Bounds,"Viewmodel does not enlarge world framing or movement bounds");
  var shot=project.Document.Camera.Shots.Single();var editor=new ShotEditor();editor.Attach(project,project.Document.SelectedDemoId);var window=new NativeStageWindow(shot,scene,editor.CreatePreviewBridge(shot.Id)){ShowActivated=false};
  try
  {
   Check(window.Stage.HasViewmodel,"Native camera studio renders a separate first-person layer");
   var world=new NativeStage(shot,old);var a=Pixels(window.Stage.RenderCleanFrame(640,360));var b=Pixels(world.RenderCleanFrame(640,360));var mask=Enumerable.Range(640*180,640*180).Where(i=>!a.AsSpan(i*4,3).SequenceEqual(b.AsSpan(i*4,3))).ToArray();
   Check(mask.Length>10000,"Recovered arms/weapon visibly change the lower half of the actual map view");
   var pose=window.Stage.CurrentPose;window.Stage.SetPose(pose with{X=pose.X+300,Yaw=pose.Yaw+40},0);var moved=Pixels(window.Stage.RenderCleanFrame(640,360));var stable=mask.Count(i=>a.AsSpan(i*4,3).SequenceEqual(moved.AsSpan(i*4,3)));
   Check(stable>mask.Length*.85,"Camera-relative pose stays attached to the view while world position and yaw change");
   window.Stage.SetPose(pose,0);Click(window,"MoveForward");Check(window.HasUncapturedView,"Movement through the actual native control marks the camera uncaptured");Click(window,"CaptureKey");
   var timeline=(Slider)window.FindName("SceneTimeline");timeline.Value=2000;Click(window,"MoveRight");window.LookCamera(12,-5);((Slider)window.FindName("PreviewFov")).Value=95;Click(window,"CaptureKey");
   var last=window.Stage.CurrentPose;Check(CameraMath.Sample(project.Document.Camera.Shots.Single(),2000)==last,"First-person path captures movement, look and horizontal lens at the endpoint");
   timeline.Value=1000;var mid=Pixels(window.Stage.RenderCleanFrame(640,360));timeline.Value=0;timeline.Value=1900;timeline.Value=1000;Check(mid.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Random scrubs reproduce identical first-person geometry pixels");
   Click(window,"SaveCapturedProject");var reopened=ProjectSession.Open(editable);Check(reopened.Document.Scene!.ScopeNote==scene.ScopeNote&&reopened.Document.Camera.Shots.Single().Keys[^1].Fov==95,"Saved project retains the first-person scene, authored path and limits");
   timeline.Value=0;var preview=Png(window.Stage.RenderCleanFrame(1280,720));File.WriteAllBytes(Path.Combine(root,"first-person-clean.png"),preview);
   var c=(FrameworkElement)window.Content;c.Measure(new Size(1280,840));c.Arrange(new Rect(0,0,1280,840));c.UpdateLayout();var offscreen=new RenderTargetBitmap(1280,840,96,96,PixelFormats.Pbgra32);offscreen.Render(c);File.WriteAllBytes(Path.Combine(root,"first-person-studio-offscreen.png"),Png(offscreen));
   var exportParent=Path.Combine(root,"exports");Directory.CreateDirectory(exportParent);var output=await editor.ExportSceneToAsync(exportParent,24,shot.Id);var repeat=Path.Combine(root,"repeat-export");await NativeStage.ExportSequenceAsync(editable,repeat,24,shot.Id);
   using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"proof.json")));var frames=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
   Check(frames.Length==49&&proof.RootElement.GetProperty("Complete").GetBoolean(),"First-person path exports 49 complete clean 1280x720 frames at 24 FPS");
   Check(proof.RootElement.GetProperty("SceneScopeNote").GetString()==scene.ScopeNote,"Export proof retains approximation and missing-cosmetic disclosures");
   Check(Directory.GetFiles(output,"frame-*.png").All(f=>ProjectSession.Hash(f)==ProjectSession.Hash(Path.Combine(repeat,Path.GetFileName(f)))),"Two first-person camera-path exports match byte-for-byte");
   Check(Convert.ToHexString(SHA256.HashData(preview)).ToLowerInvariant()==frames[0].GetProperty("Sha256").GetString(),"Native first-person preview matches the exported first frame exactly");
   Check(frames[0].GetProperty("Sha256").GetString()!=frames[^1].GetProperty("Sha256").GetString(),"Authored camera/lens motion changes the first-person export");
   var denied=false;try{await NativeStage.ExportSequenceAsync(editable,output,24,shot.Id);}catch(IOException){denied=true;}Check(denied,"First-person export refuses an existing output directory");
   string screenshotKind="Actual WPF controls rendered offscreen",screenBlock="";var nativeKeyboard=false;var nativeWheel=false;
   if(Process.GetProcesses().Any(p=>p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))screenBlock="Own-window display/capture skipped because a VALORANT process is running.";
   else
   {
    window.Show();await Task.Delay(150);window.UpdateLayout();
    var initial=window.Stage.CurrentPose;var inputSource=PresentationSource.FromVisual(window)??throw new Exception("Own-window input source missing.");window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,inputSource,Environment.TickCount,Key.W){RoutedEvent=Keyboard.PreviewKeyDownEvent});nativeKeyboard=window.Stage.CurrentPose!=initial;
    var fov=window.Stage.CurrentPose.Fov;window.Stage.NavigationSurface.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120){RoutedEvent=Mouse.MouseWheelEvent});nativeWheel=window.Stage.CurrentPose.Fov<fov;
    Check(nativeKeyboard,"Synthetic W event traverses the real WPF keyboard route in the shown native window");Check(nativeWheel,"Synthetic wheel event traverses the real WPF mouse route in the shown native window");Click(window,"ResetView");
    try{screenshotKind=NativeWindowCapture.Save(window,Path.Combine(root,"first-person-studio-native-window.png"));}catch(Exception error){screenBlock=error.Message;}
   }
   Check(ProjectSession.Hash(manifest)==before&&ProjectSession.Hash(source.ResolveScene())==sceneBefore,"Original bundled project and imported first-person scene remain unchanged");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,ViewmodelPixels=mask.Length,StableViewmodelPixels=stable,Frames=frames.Length,ExportDirectory=output,RepeatExportDirectory=repeat,SceneSha256=sceneBefore,ScopeNote=scene.ScopeNote,ActualAssetPose=true,ReplayPoseVerified=false,CosmeticsVerified=false,CameraRelativeOverlay=true,WorldOcclusionReproduced=false,Screenshot=screenshotKind,NativeScreenshotBlock=screenBlock,SyntheticRoutedKeyboardVerified=nativeKeyboard,SyntheticRoutedWheelVerified=nativeWheel,PhysicalMouseKeyboardVerified=false,FolderPickerVerified=false,DesktopInputBlock="No supported general desktop input/automation tool is exposed in this environment; physical input and interactive folder selection were not attempted."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
static class NativeWindowCapture
{
 [StructLayout(LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")]static extern bool GetWindowRect(nint h,out Rect r);
 [DllImport("user32.dll")]static extern nint GetWindowDC(nint h);
 [DllImport("user32.dll")]static extern int ReleaseDC(nint h,nint dc);
 [DllImport("user32.dll")]static extern bool PrintWindow(nint h,nint dc,uint flags);
 [DllImport("gdi32.dll")]static extern nint CreateCompatibleDC(nint dc);
 [DllImport("gdi32.dll")]static extern nint CreateCompatibleBitmap(nint dc,int w,int h);
 [DllImport("gdi32.dll")]static extern nint SelectObject(nint dc,nint obj);
 [DllImport("gdi32.dll")]static extern bool DeleteObject(nint obj);
 [DllImport("gdi32.dll")]static extern bool DeleteDC(nint dc);
 static bool HasStudioPixels(BitmapSource image)
 {
  var converted=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);var p=new byte[converted.PixelWidth*converted.PixelHeight*4];converted.CopyPixels(p,converted.PixelWidth*4,0);var dark=0;var colored=0;for(var i=0;i<p.Length;i+=4){if(p[i]<80&&p[i+1]<80&&p[i+2]<80)dark++;if(Math.Max(p[i],Math.Max(p[i+1],p[i+2]))-Math.Min(p[i],Math.Min(p[i+1],p[i+2]))>20)colored++;}return dark>10000&&colored>10000;
 }
 // Off-screen (MVM_OFFSCREEN=1) windows give PrintWindow no GL pixels; use the headless composite there.
 public static async Task<string> SaveAsync(Window window,string path)
 {
  if(!NativePlacement.Offscreen||window is not NativeStageWindow stage)return Save(window,path);
  await UiCapture.CompositeAsync(stage,path);
  return "Own WPF window content rendered headlessly with its GPU viewport read-back composited; off-screen, no screen pixels, no title bar";
 }
 public static string Save(Window window,string path)
 {
  if(Process.GetProcesses().Any(p=>p.Id!=Environment.ProcessId&&p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))throw new IOException("Own-window screenshot skipped because a VALORANT process is running.");
  var hwnd=new WindowInteropHelper(window).Handle;if(hwnd==0||!GetWindowRect(hwnd,out var r))throw new IOException("Own native window bounds unavailable.");var dc=GetWindowDC(hwnd);if(dc==0)throw new IOException("Own window capture context unavailable.");var mem=CreateCompatibleDC(dc);var bitmap=CreateCompatibleBitmap(dc,r.Right-r.Left,r.Bottom-r.Top);var old=SelectObject(mem,bitmap);
  try
  {
   var printed=PrintWindow(hwnd,mem,2);var image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
   if(!printed||!HasStudioPixels(image))throw new IOException("Own-window PrintWindow capture has no usable studio pixels. BitBlt fallback was rejected because it cannot reliably target this editor in the execution environment; only the explicitly offscreen render is available.");var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);png.Save(file);return "Actual shown own WPF window captured with Windows PrintWindow; content requires visual inspection; no foreground activation or game capture";
  }
  finally{SelectObject(mem,old);DeleteObject(bitmap);DeleteDC(mem);ReleaseDC(hwnd,dc);}
 }
}
static class FirstPersonCapture
{
 public static async Task RunAsync(string manifest,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");Directory.CreateDirectory(root);var project=ProjectSession.Open(manifest);var scene=await project.LoadImportedSceneAsync();var editor=new ShotEditor();editor.Attach(project,project.Document.SelectedDemoId);var window=new NativeStageWindow(project.Document.Camera.Shots.Single(),scene,editor.CreatePreviewBridge(project.Document.Camera.Shots.Single().Id)){ShowActivated=false};
  try
  {
   var c=(FrameworkElement)window.Content;c.Measure(new Size(1280,840));c.Arrange(new Rect(0,0,1280,840));c.UpdateLayout();var bitmap=new RenderTargetBitmap(1280,840,96,96,PixelFormats.Pbgra32);bitmap.Render(c);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var output=new FileStream(Path.Combine(root,"first-person-studio-offscreen.png"),FileMode.CreateNew,FileAccess.Write))png.Save(output);
   var block="";var kind="Actual WPF controls rendered offscreen at the initial saved camera; no physical screen claim";
   if(Process.GetProcesses().Any(p=>p.ProcessName.StartsWith("VALORANT",StringComparison.OrdinalIgnoreCase)))block="Native capture skipped because VALORANT is running.";
   else{window.Show();await Task.Delay(150);window.UpdateLayout();try{kind=NativeWindowCapture.Save(window,Path.Combine(root,"first-person-studio-native-window.png"));}catch(Exception error){block=error.Message;}}
   File.WriteAllText(Path.Combine(root,"capture.json"),JsonSerializer.Serialize(new{Screenshot=kind,NativeScreenshotBlock=block,SceneSha256=project.Document.Scene!.Sha256,InitialPose=window.Stage.CurrentPose,ScopeNote=scene.ScopeNote,PhysicalMouseKeyboardVerified=false,FolderPickerVerified=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
