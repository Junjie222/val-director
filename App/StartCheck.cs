using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;

// --check-start <new folder> [seconds]: the ordinary start, looked at from the inside. It runs what a double-click runs (startup checks and
// automatic replay preparation included), pictures Home, Play yourself, Setup and Prepare map, writes down what the app found and which
// files it has loaded, and closes the way a user does. Off-screen only. tests/Release/Test-CleanMachine.ps1 reads the result.
static class StartCheck
{
 internal const string Argument="--check-start",Schema="valorant-director-start-check-1";
 internal static async Task RunAsync(Application app,string output,int settle)
 {
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  output=Path.GetFullPath(output);if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new output folder.");Directory.CreateDirectory(output);
  MatchReadiness.ForChecks=MatchReadiness.Live;LaunchDefaults.Apply([]);StartupChecks.RunForChecks=true;CrashReporter.CrashDialog=ErrorDialog.ShowCrash;CrashReporter.Install(app);StartupChecks.Start(RenderSettings.OutputFolder);
  var ended=new TaskCompletionSource<int>();var start=StudioStartup.RunAsync(app,null,code=>ended.TrySetResult(code),null);
  var watch=Stopwatch.StartNew();while(!LoaderLaunch.IsOpen||LoaderLaunch.Handle==0){if(start.IsFaulted)await start;if(ended.Task.IsCompleted||watch.Elapsed.TotalSeconds>60)throw new TimeoutException("The start screen did not open.");await Task.Delay(50);}
  await StartupChecks.Issues;await LoaderLaunch.OnLoaderAsync(async w=>{while(w.NoticesLoading is null||w.RecentsLoading is null)await Task.Delay(50);await w.NoticesLoading;await w.RecentsLoading;});
  await Task.Delay(TimeSpan.FromSeconds(settle));
  var pages=new Dictionary<string,object>();
  await Shot("home");pages["home"]=await LoaderLaunch.OnLoaderAsync(w=>(object)new{w.PageName,w.ErrorText,NewProjectEnabled=w.Demos.Any(d=>d.CanStart),Notices=w.NoticeIds.Select(id=>new{Id=id,Text=w.NoticeText(id)}).ToArray(),
   Demos=w.Demos.Select(d=>new{d.Title,d.Subtitle,d.Supported,d.Prepared,d.ToPrepare,State=d.PreparationState?.ToString(),d.UnsupportedReason}).ToArray()});
  await LoaderLaunch.OnLoaderAsync(w=>{w.Press("tab-demos");w.PickDemo(w.Demos.FirstOrDefault(d=>!d.Supported)??w.Demos.FirstOrDefault());return 0;});await Task.Delay(700);await Shot("demos");
  await LoaderLaunch.OnLoaderAsync(async w=>{w.Press("play-yourself");await w.PlayLoading!;});await Task.Delay(1500);
  await Shot("play-yourself");pages["play-yourself"]=await LoaderLaunch.OnLoaderAsync(w=>(object)new{w.PageName,w.PlayStatusText});
  await LoaderLaunch.OnLoaderAsync(w=>{w.Press("setup");return 0;});await LoaderLaunch.OnLoaderAsync(w=>w.SetupChecking!);await Task.Delay(300);
  await Shot("setup");
  await LoaderLaunch.OnLoaderAsync(async w=>
  {
   pages["setup"]=w.SetupShown!.Items.Select(i=>new{i.Feature,State=i.State.ToString(),i.Explanation,i.Diagnostics}).ToArray();w.Press("tab-projects");
   var map=new MapPreparationWindow(w);Show(map);await Task.Delay(3000);Save(map,Path.Combine(output,"prepare-map.png"));map.Close();
  });
  using var me=Process.GetCurrentProcess();var probe=StartupChecks.LastProbe;
  var report=new{Schema,Version=AppVersion.Text,App=AppContext.BaseDirectory,Runtime=Path.GetDirectoryName(typeof(object).Assembly.Location),Framework=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
   Folders=new{LinkPaths.Local,LinkPaths.Documents,Projects=CineProjectStore.DefaultProjectsFolder,Renders=RenderSettings.OutputFolder,Demos=DemoDiscovery.DefaultFolder,Workspace=PreparationStorage.AvailableRoot(AppContext.BaseDirectory),PlayYourself.TakesFolder,PlayYourself.DataFolder},
   Graphics=new{probe?.Supported,probe?.Vendor,probe?.Renderer,probe?.Version,probe?.Tracing,Cards=PcChecks.Cards()},Pages=pages,Replays=ReplayPacks.All.Select(p=>new{p.Title,Present=File.Exists(p.ReplayPath)}).ToArray(),
   Modules=me.Modules.Cast<ProcessModule>().Select(m=>m.FileName).Order(StringComparer.OrdinalIgnoreCase).ToArray()};
  File.WriteAllText(Path.Combine(output,"start-check.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
  await LoaderLaunch.OnLoaderAsync(w=>{w.Dispatcher.BeginInvoke(w.Close);return 0;});
  var code=await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));await start.WaitAsync(TimeSpan.FromSeconds(30));if(code!=0)throw new InvalidOperationException($"The start screen ended with code {code}.");
  async Task Shot(string name){var file=Path.Combine(output,name+".png");await LoaderLaunch.OnLoaderAsync(w=>{w.Capture(file);return 0;});}
 }
 static void Show(Window window)
 {
  window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Show();window.UpdateLayout();
 }
 static void Save(Window window,string path)
 {
  window.UpdateLayout();var root=(FrameworkElement)window.Content;var dpi=VisualTreeHelper.GetDpi(root);var bounds=new Rect(0,0,root.ActualWidth+root.Margin.Left+root.Margin.Right,root.ActualHeight+root.Margin.Top+root.Margin.Bottom);
  var inner=new Rect(root.Margin.Left,root.Margin.Top,root.ActualWidth,root.ActualHeight);var visual=new DrawingVisual();
  using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(window.Background,null,bounds);
   dc.DrawRectangle(new VisualBrush(root){Stretch=Stretch.None,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=inner,ViewportUnits=BrushMappingMode.Absolute,Viewport=inner,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top},null,inner);
  }
  var bitmap=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width*dpi.DpiScaleX),(int)Math.Ceiling(bounds.Height*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);bitmap.Render(visual);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);encoder.Save(file);
 }
}
