using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
public partial class App : Application
{
 protected override async void OnStartup(StartupEventArgs e)
 {
  base.OnStartup(e);
  if(e.Args.Length>0&&e.Args[0].StartsWith("--"))ShutdownMode=ShutdownMode.OnExplicitShutdown;
  if(e.Args.Length==3&&e.Args[0]=="--verify-base-material")
  {try{await BaseMaterialVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-base-support")
  {try{BaseMaterialVerification.BaseSupport(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-material-linear")
  {try{BaseMaterialVerification.Tint(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-fidelity")
  {try{await ReplayFidelityVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--capture-replay")
  {try{await ReplayCapture.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"capture-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=3&&e.Args.Length<=4&&e.Args[0]=="--render-replay-sequence")
  {try{var clip=await ReplayClip.OpenReplayAsync(e.Args[1]);await ReplaySequenceExport.RunAsync(clip,e.Args[2],e.Args.Length==4?int.Parse(e.Args[3]):24);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-replay")
  {try{await ReplaySliceVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-replay-support")
  {try{ReplaySliceVerification.CheckSupport(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--capture-first-person")
  {try{await FirstPersonCapture.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"capture-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-first-person")
  {try{await FirstPersonVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-bsite")
  {try{await BsiteMilestoneVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-bsite-scope")
  {try{BsiteScopeVerification.Run(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){if(!File.Exists(e.Args[2]))File.WriteAllText(e.Args[2],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-mesh")
  {if(File.Exists(e.Args[1])||Directory.Exists(e.Args[1])){Shutdown(2);return;}try{var checks=new List<string>();MeshReuseVerification.Run((value,name)=>{if(!value)throw new Exception(name);checks.Add(name);});File.WriteAllText(e.Args[1],System.Text.Json.JsonSerializer.Serialize(new{Passed=true,Checks=checks}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--profile-render")
  {try{await RenderProfiling.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){try{File.WriteAllText(e.Args[2]+".error.txt",error.ToString());}catch{}Shutdown(1);}return;}
  if(e.Args.Length>=3&&e.Args[0]=="--benchmark-scene")
  {try{await ScenePerformance.RunAsync(e.Args[1],e.Args[2],e.Args.Length>3?int.Parse(e.Args[3]):1280,e.Args.Length>4?int.Parse(e.Args[4]):720,e.Args.Length>5?int.Parse(e.Args[5]):24);Shutdown(0);}catch(Exception error){Console.Error.WriteLine(error);Shutdown(1);}return;}
  if(e.Args.Length>0&&e.Args[0].StartsWith("--")&&(e.Args.Length<3||e.Args[0] is not ("--verify" or "--render-preview" or "--render-authoring" or "--render-stage-sequence" or "--render-imported-sequence"))){Shutdown(2);return;}
  if(e.Args.Length>=3&&e.Args[0] is "--verify" or "--render-preview" or "--render-authoring")
  {var extension=e.Args[0]=="--verify"?".json":".png";if(!string.Equals(Path.GetExtension(e.Args[2]),extension,StringComparison.OrdinalIgnoreCase)||File.Exists(e.Args[2])||Directory.Exists(e.Args[2])){Shutdown(2);return;}}
  if(e.Args.Length>0&&(e.Args[0]=="--render-stage-sequence"||e.Args[0]=="--render-imported-sequence"))
  {try{NativeStage.ExportSequence(e.Args[1],e.Args[2],e.Args.Length>3?int.Parse(e.Args[3]):12,e.Args[0]=="--render-imported-sequence");Shutdown(0);}catch(Exception error){Console.Error.WriteLine(error);Shutdown(1);}return;}
  if(e.Args.Length > 0 && e.Args[0] == "--verify")
  {
   try { await Verification.RunAsync(e.Args[1],e.Args[2],e.Args.Length>3?e.Args[3]:null); Shutdown(0); }
   catch(Exception error) { try{File.WriteAllText(e.Args[2],error.ToString());}catch(Exception outputError){Console.Error.WriteLine(outputError);} Shutdown(1); }
   return;
  }
  if(e.Args.Length > 0 && (e.Args[0] == "--render-preview"||e.Args[0]=="--render-authoring"))
  {
   try
   {
    var window=new MainWindow(e.Args[1]=="-"?null:ProjectSession.Open(e.Args[1]),true);
    if(e.Args[0]=="--render-authoring")
    {window.ShowAuthoring();((System.Windows.Controls.Button)window.CameraEditor.FindName("SampleButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));window.Status.Text="Offscreen actual WPF - public replay metadata with a synthetic manual camera example";}
    var width=e.Args.Length>3?Math.Max(1000,int.Parse(e.Args[3])):1280;
    var height=e.Args.Length>4?Math.Max(680,int.Parse(e.Args[4])):800;
    var root=(FrameworkElement)window.Content;
    root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var output=File.Create(e.Args[2]);encoder.Save(output);Shutdown(0);
   }
   catch(Exception error){try{using var diagnostic=new StreamWriter(new FileStream(e.Args[2]+".error.txt",FileMode.CreateNew,FileAccess.Write));diagnostic.Write(error);}catch(Exception outputError){Console.Error.WriteLine(outputError);}Shutdown(1);}
   return;
  }
  var seed=Path.Combine(AppContext.BaseDirectory,"sample-project","B Site static snapshot.mvmproject");
  if(e.Args.Length==0||(e.Args.Length==1&&string.Equals(Path.GetExtension(e.Args[0]),".vrf",StringComparison.OrdinalIgnoreCase))){await ReplayViewerLauncher.ShowAsync(e.Args.Length==1?e.Args[0]:ReplayViewerLauncher.BundledReplay);return;}
  try
  {
   var path=e.Args.Length==1?Path.GetFullPath(e.Args[0]):seed;
   if(e.Args.Length==1&&!File.Exists(path))throw new FileNotFoundException("Project file is missing.",path);
   var project=File.Exists(path)?ProjectSession.Open(path):null;var main=new MainWindow(project){Title="VALORANT MVM - B Site development snapshot"};
   if(project?.Document.Scene is not null){main.ShowAuthoring();main.Status.Text="Frozen B Site snapshot loaded. Preview scene opens the existing camera studio; the timeline moves only your camera.";}
   else main.Status.Text="B Site development build. Open the bundled sample project to start; no game connection.";
   main.Show();
  }
  catch(Exception error){MessageBox.Show("Could not open the development project: "+error.Message,"B Site development build",MessageBoxButton.OK,MessageBoxImage.Error);Shutdown(1);}
 }
}
