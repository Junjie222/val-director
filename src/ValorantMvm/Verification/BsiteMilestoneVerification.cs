using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
static class BsiteMilestoneVerification
{
 static void Click(NativeStageWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static byte[] Pixels(BitmapSource bitmap){var data=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(data,bitmap.PixelWidth*4,0);return data;}
 static IEnumerable<TextBlock> Texts(DependencyObject root){if(root is TextBlock text)yield return text;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Texts(VisualTreeHelper.GetChild(root,i)))yield return child;}
 static void Save(BitmapSource bitmap,string path){var writer=new PngBitmapEncoder();writer.Frames.Add(BitmapFrame.Create(bitmap));using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);writer.Save(output);}
 static string PngHash(BitmapSource bitmap){var writer=new PngBitmapEncoder();writer.Frames.Add(BitmapFrame.Create(bitmap));using var output=new MemoryStream();writer.Save(output);return Convert.ToHexString(SHA256.HashData(output.ToArray())).ToLowerInvariant();}
 public static async Task RunAsync(string sourceProject,string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool value,string label){if(!value)throw new Exception("Failed: "+label);checks.Add(label);}
  Check(File.Exists(sourceProject),"Bundled actual B Site project exists");
  var source=ProjectSession.Open(sourceProject);var sourceHash=ProjectSession.Hash(sourceProject);var sourceScene=source.ResolveScene();var sourceSceneHash=ProjectSession.Hash(sourceScene);
  var directory=Path.Combine(root,"editable-project");Directory.CreateDirectory(directory);foreach(var folder in new[]{"scenes","media"}){var destination=Path.Combine(directory,folder);Directory.CreateDirectory(destination);foreach(var file in Directory.GetFiles(Path.Combine(source.Root,folder)))File.Copy(file,Path.Combine(destination,Path.GetFileName(file)));}
  var manifest=Path.Combine(directory,Path.GetFileName(sourceProject));File.Copy(sourceProject,manifest);var project=ProjectSession.Open(manifest);var scene=await project.LoadImportedSceneAsync();
  Check(scene.TriangleCount==19075&&scene.TexturedMaterials>=18,"Actual 19075-triangle textured B Site slice loads in the native importer");
  Check(scene.ScopeNote.Contains("50.834")&&scene.ScopeNote.Contains("Camera timeline only")&&scene.ScopeNote.Contains("poses absent")&&scene.ScopeNote.Contains("VFX"),"Frozen sample, camera-only timeline, absent poses and VFX limits are explicit");
  Check(project.Document.Scene!.ScopeNote==scene.ScopeNote,"Project preserves the hash-bound asset scope disclosure");
  var shot=project.Document.Camera.Shots.Single();var expected=new CameraPose(5952.99,4152.73,417.42850426007453,111.9012451171875,-13.524169921875,0,103);
  Check(CameraMath.Sample(shot,0)==expected,"Initial camera uses the observed sample with the explicit UE-to-native coordinate mapping");
  var basis=NativeStage.CameraBasis(expected);var y=21.9012451171875*Math.PI/180;var p=-13.524169921875*Math.PI/180;var direction=new Vector3D(Math.Cos(p)*Math.Cos(y),-Math.Cos(p)*Math.Sin(y),Math.Sin(p));
  Check((basis.Forward-direction).Length<1e-12,"Native view direction agrees with the independently converted observed movement direction");
  var editor=new ShotEditor();editor.Attach(project,project.Document.SelectedDemoId);var window=new NativeStageWindow(shot,scene,editor.CreatePreviewBridge(shot.Id));
  try
  {
   var initial=window.Stage.CurrentPose;var initialPixels=Pixels(window.Stage.RenderCleanFrame(640,360));
   window.Stage.RenderFrame(1000,700);Check(Texts(window.Stage).Any(t=>t.Text==scene.ScopeNote),"Actual native viewport visibly retains the scene limitations");
   Click(window,"MoveForward");var first=window.Stage.CurrentPose;
   Check(first!=initial&&window.HasUncapturedView&&!initialPixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Existing movement button changes camera position and actual geometry pixels");
   Check(!((Button)window.FindName("SaveCapturedProject")).IsEnabled&&!((Button)window.FindName("ExportFrames")).IsEnabled,"Uncaptured views cannot silently save or export");
   Click(window,"CaptureKey");Check(CameraMath.Sample(project.Document.Camera.Shots.Single(),0)==first&&!window.HasUncapturedView,"Existing capture updates the first key with the visible pose");
   var timeline=(Slider)window.FindName("SceneTimeline");timeline.Value=2000;Click(window,"MoveRight");Click(window,"MoveUp");window.LookCamera(12,-5);((Slider)window.FindName("PreviewFov")).Value=95;var last=window.Stage.CurrentPose;Click(window,"CaptureKey");
   Check(CameraMath.Sample(project.Document.Camera.Shots.Single(),2000)==last,"Second composed endpoint captures movement, look and lens through existing controls");
   timeline.Value=1000;var midpoint=window.Stage.CurrentPose;Check(Math.Abs(midpoint.X-(first.X+last.X)/2)<1e-9&&Math.Abs(midpoint.Fov-(first.Fov+last.Fov)/2)<1e-9,"Scrubbed midpoint agrees with the deterministic camera sampler");
   var same=Pixels(window.Stage.RenderCleanFrame(640,360));timeline.Value=0;timeline.Value=1900;timeline.Value=1000;Check(same.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Random camera seeks reproduce identical actual-scene pixels");
   Click(window,"PlayPath");await Task.Delay(90);Click(window,"PausePath");var paused=window.Stage.TimeMs;Check(paused>1000&&paused<2000,"Existing Play/Pause advances and pauses the camera path");await Task.Delay(60);Check(window.Stage.TimeMs==paused,"Pause retains the sampled camera time");
   Click(window,"SaveCapturedProject");var reopened=ProjectSession.Open(manifest);Check(CameraMath.Sample(reopened.Document.Camera.Shots.Single(),2000)==last&&reopened.Document.Scene!.ScopeNote==scene.ScopeNote,"Saved project round-trip retains captured path and scope limits");
   timeline.Value=0;Save(window.Stage.RenderCleanFrame(1280,720),Path.Combine(root,"native-initial-clean.png"));
   var content=(FrameworkElement)window.Content;content.Measure(new Size(1280,840));content.Arrange(new Rect(0,0,1280,840));content.UpdateLayout();var screenshot=new RenderTargetBitmap(1280,840,96,96,PixelFormats.Pbgra32);screenshot.Render(content);Save(screenshot,Path.Combine(root,"native-camera-studio-offscreen.png"));
   var exports=Path.Combine(root,"exports");Directory.CreateDirectory(exports);var output=await editor.ExportSceneToAsync(exports,24,shot.Id);var repeat=Path.Combine(root,"repeat-export");await NativeStage.ExportSequenceAsync(manifest,repeat,24,shot.Id);
   using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"proof.json")));var q=proof.RootElement;var frames=q.GetProperty("Frames").EnumerateArray().ToArray();
   Check(q.GetProperty("Complete").GetBoolean()&&frames.Length==49&&q.GetProperty("Width").GetInt32()==1280&&q.GetProperty("Height").GetInt32()==720&&!q.GetProperty("Overlays").GetBoolean(),"Existing exporter writes 49 clean 1280x720 frames at 24 FPS for the two-second path");
   Check(q.GetProperty("SceneScopeNote").GetString()==scene.ScopeNote,"Export proof retains the frozen-scene disclosure");
   Check(Directory.GetFiles(output,"frame-*.png").All(f=>ProjectSession.Hash(f)==ProjectSession.Hash(Path.Combine(repeat,Path.GetFileName(f)))),"Repeated actual-scene exports produce identical PNG bytes");
   Check(frames[0].GetProperty("Sha256").GetString()!=frames[^1].GetProperty("Sha256").GetString(),"Exported geometry pixels change across the actual authored camera path");
   window.Stage.SetTime(0);Check(PngHash(window.Stage.RenderCleanFrame(1280,720))==frames[0].GetProperty("Sha256").GetString(),"Preview and exported first frame share the same saved camera and renderer");
   var rejected=false;try{await NativeStage.ExportSequenceAsync(manifest,output,24,shot.Id);}catch(IOException){rejected=true;}Check(rejected,"Existing frame output cannot be overwritten");
   var scenePath=project.ResolveScene();var bytes=File.ReadAllBytes(scenePath);File.AppendAllText(scenePath,"synthetic verification mutation of this disposable copy");rejected=false;try{project.LoadImportedScene();}catch(InvalidDataException){rejected=true;}File.WriteAllBytes(scenePath,bytes);Check(rejected,"Modified project scene is refused by existing identity checks");
   Check(ProjectSession.Hash(sourceProject)==sourceHash&&ProjectSession.Hash(sourceScene)==sourceSceneHash,"Verification preserves the bundled source project and original assembled scene");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,NativeRenderer="WPF Viewport3D",Screenshot="Actual WPF controls rendered offscreen; physical mouse/keyboard and folder picker not exercised",Frames=frames.Length,ExportDirectory=output,RepeatExportDirectory=repeat,SceneSha256=sourceSceneHash,ScopeNote=scene.ScopeNote,CompleteReplayPlayback=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
