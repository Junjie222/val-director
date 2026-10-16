using System.Windows;
namespace ValorantMvm;
static class ReplayViewerLauncher
{
 public static string BundledReplay=>Path.Combine(ReplayClip.DataDirectory,"owned.vrf");
 public static async Task<NativeStageWindow> CreateAsync(string replay)
 {
  var clip=await ReplayClip.OpenReplayAsync(replay);var scene=await LoadSceneAsync(clip);
  return new NativeStageWindow(clip.CameraEnvelope(),scene,null,clip){Title="VALORANT MVM - replay POV",ShowActivated=false};
 }
 internal static Task<GltfScene> LoadSceneAsync(ReplayClip clip)=>Task.Run(()=>
 {
  var scene=GltfScene.Load(clip.ScenePath,100);
  if(scene.SourceSha256!=ReplayClip.ExpectedSceneSha256||scene.ReplayBoltModel.Children.Count!=2||scene.CameraRelativeTriangleCount!=17393)throw new InvalidDataException("Replay scene does not match this validated slice.");
  scene.ReplayAnimation=ViewmodelAnimation.Load(clip.AnimationDataPath,scene,clip.ShotTimeMs);
  scene.ReplayAdditive=ViewmodelAdditive.Load(Path.GetDirectoryName(clip.ScenePath)!,scene.ReplayAnimation);return scene;
 });
 public static async Task ShowAsync(string path)
 {
  try{var window=await CreateAsync(path);window.Show();}
  catch(Exception error){var window=new ReplayOpenWindow(error.Message);window.Show();}
 }
}
sealed class ReplayOpenWindow : Window
{
 public ReplayOpenWindow(string message)
 {
  Title="VALORANT MVM - open replay";Width=700;Height=280;Background=(System.Windows.Media.Brush)Application.Current.Resources["Base"];ShowActivated=false;
  var panel=new System.Windows.Controls.StackPanel{Margin=new(24)};Content=panel;panel.Children.Add(new System.Windows.Controls.TextBlock{Text="Open your replay",FontSize=22});panel.Children.Add(new System.Windows.Controls.TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new(0,12,0,20)});
  var button=new System.Windows.Controls.Button{Content="Open replay",Style=(Style)Application.Current.Resources["Primary"],HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(button);
  button.Click+=async(s,e)=>{var picker=new Microsoft.Win32.OpenFileDialog{Title="Open replay",Filter="VALORANT replay (*.vrf)|*.vrf"};if(picker.ShowDialog(this)!=true)return;button.IsEnabled=false;try{var viewer=await ReplayViewerLauncher.CreateAsync(picker.FileName);viewer.Show();Close();}catch(Exception error){((System.Windows.Controls.TextBlock)panel.Children[1]).Text=error.Message;}finally{button.IsEnabled=true;}};
 }
}
