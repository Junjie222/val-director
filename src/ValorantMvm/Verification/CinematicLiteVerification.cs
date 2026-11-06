using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ValorantMvm;

// Asset-free CPU/project and native WPF checks. Never creates a GPU viewport or renders a replay.
static class CinematicLiteVerification
{
 static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
 {
  yield return parent;
  foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
   foreach(var item in Descendants(child))yield return item;
 }
 public static void Run(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var originalQuality=RenderSettings.Quality;var originalSize=RenderSettings.Size;var originalRate=RenderSettings.CustomFrameRate;var originalSpeed=RenderSettings.Speed;
  var originalFolder=RenderSettings.OutputFolder;var originalComposition=RenderSettings.CaptureComposition();var originalPasses=RenderSettings.Passes;var originalOpen=RenderSettings.OpenFolderWhenDone;
  var originalTrace=Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE");var originalSpp=Environment.GetEnvironmentVariable("MVM_EXPORT_SPP");Window? owner=null;
  try
  {
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",null);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",null);
   var expected=new[]{("Fast",0),("Preview",64),("High",256),("Cinematic",1024),("Cinematic Lite",16)};
   for(var id=0;id<expected.Length;id++)
   {
    RenderSettings.Quality=id;Check(RenderSettings.Qualities[id].Label==expected[id].Item1&&RenderSettings.Samples==expected[id].Item2&&RenderSettings.PathTraced==(id!=0),$"Stable quality ID {id} selects its original renderer and export budget.");
    var project=CineProject.CreateNew("Quality round trip",new string('a',64),Path.Combine(root,"owned.vrf"),new DateTimeOffset(2026,11,1,0,0,0,TimeSpan.Zero));project.Render.Quality=id;project.Render.Size=3;project.Render.FrameRate="300";project.Render.Speed=.5;
    var bytes=CineProjectStore.Serialize(project);var path=Path.Combine(root,$"quality-{id}.mvmcine");File.WriteAllBytes(path,bytes);var read=CineProjectStore.Read(path);
    Check(read.Render.Quality==id&&read.Render.Size==3&&read.Render.FrameRate=="300"&&read.Render.Speed==.5&&CineProjectStore.Serialize(read).AsSpan().SequenceEqual(bytes),$"Project quality {id} round trips byte-identically without changing size, rate or speed.");
   }
   var authored=new CompositionSettings{DepthOfField=true,ApertureFStop=1.4,FocusDistanceCm=450,AutoFocus=false,ExposureEv=.5,AdaptiveSampling=false};
   var previewSamples=new[]{0,64,128,256,16};
   for(var id=0;id<previewSamples.Length;id++)
   {
    var request=RenderPreviewRequest.Create(authored,id,3840,2160);
    Check(request.Quality==id&&request.Samples==previewSamples[id]&&request.Width==1280&&request.Height==720&&request.Composition==authored&&!ReferenceEquals(request.Composition,authored),$"Quality {id} preview preserves the full lens/look snapshot and capped dimensions with its own budget.");
   }
   RenderSettings.Quality=4;Check(RenderSettings.Samples==16&&RenderSettings.SecondsPerFrame(4,1)<RenderSettings.SecondsPerFrame(1,1),"Cinematic Lite exports sixteen samples with a lower estimate than Preview.");
   var timing=new RenderTimeEstimate(1280,720,64,1280L*720*64,false,8,2,1,1);
   Check(Math.Abs(timing.SecondsFor(1280,720,16)-6)<1e-9&&Math.Abs(timing.SecondsFor(1280,720,64)-12)<1e-9,"Measured Lite estimates quarter only the sampling cost and retain preparation, dynamic and resolve costs.");
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE","1");Environment.SetEnvironmentVariable("MVM_EXPORT_SPP","8");Check(RenderSettings.Samples==8,"CLI low sample overrides use Cinematic Lite without losing the explicit budget.");
   Environment.SetEnvironmentVariable("MVM_EXPORT_SPP","64");RenderSettings.Quality=1;Check(RenderSettings.Samples==64,"Existing CLI Preview overrides retain quality ID 1.");
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",null);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",null);
   Check(RenderSettings.QualityDisplayOrder.SequenceEqual(new[]{0,4,1,2,3}),"Display order inserts Lite after Fast without shifting serialized IDs.");
   // A plain WPF owner exercises the actual dialog and confirmation handler without constructing a scene.
   owner=new Window{Width=1,Height=1,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};owner.Show();
   RenderSettings.OutputFolder=Path.Combine(root,"renders");Directory.CreateDirectory(RenderSettings.OutputFolder);RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=3;RenderSettings.CustomFrameRate="300";RenderSettings.Speed=.5;RenderSettings.RestoreComposition(authored);RenderSettings.Passes=new();
   foreach(var initialId in new[]{0,1,2,3,4})
   {
    RenderSettings.Quality=initialId;var dialog=new RenderDialog(owner,"Shot",1000,"Work area",1000,allowBoth:true,initial:RenderDialog.Target.Window){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};
    try
    {
     var combo=Descendants(dialog).OfType<ComboBox>().Single(c=>c.Name=="RenderQuality");
     Check(combo.SelectedIndex==Array.IndexOf(new[]{0,4,1,2,3},initialId)&&dialog.CreatePreviewRequest().Quality==initialId,$"Opening quality {initialId} selects its correct display row and preview renderer.");
     foreach(var (row,id) in new[]{(0,0),(1,4),(2,1),(3,2),(4,3)})
     {
      combo.SelectedIndex=row;var request=dialog.CreatePreviewRequest();Check(request.Quality==id&&request.Samples==previewSamples[id],$"WPF display row {row} previews stable quality ID {id} with the correct samples.");
      if(id==4)Check(Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text.Contains("600 frames",StringComparison.Ordinal)&&t.Text.Contains("16 samples/frame",StringComparison.Ordinal)),"Lite's WPF estimate uses sixteen samples for all six hundred frames at the chosen 300 fps and half speed.");
     }
     combo.SelectedIndex=Array.IndexOf(new[]{0,4,1,2,3},initialId);
     Exception? failure=null;dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{try{Descendants(dialog).OfType<Button>().Single(b=>b.Name=="RenderConfirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}catch(Exception error){failure=error;dialog.Close();}}));
     Check(dialog.ShowDialog()==true&&failure is null,$"Quality {initialId} confirms through the actual WPF Render button.");
     Check(RenderSettings.Quality==initialId&&RenderSettings.Size==3&&RenderSettings.CustomFrameRate=="300"&&RenderSettings.Speed==.5&&RenderSettings.CaptureComposition()==authored,$"Confirming quality {initialId} preserves quality identity, 4K, 300 fps, speed and authored composition.");
    }
    finally{dialog.Close();}
   }
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,AssetFree=true,GpuRendered=false,Checks=checks,Limit="Sample work is one quarter of Preview; scene setup, resolve, denoising and convergence prevent a guaranteed fourfold wall-time improvement. No native scene image-quality or movie-export acceptance is claimed."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally
  {
   owner?.Close();RenderSettings.Quality=originalQuality;RenderSettings.Size=originalSize;RenderSettings.CustomFrameRate=originalRate;RenderSettings.Speed=originalSpeed;RenderSettings.OutputFolder=originalFolder;RenderSettings.RestoreComposition(originalComposition);RenderSettings.Passes=originalPasses;RenderSettings.OpenFolderWhenDone=originalOpen;
   Environment.SetEnvironmentVariable("MVM_EXPORT_PATHTRACE",originalTrace);Environment.SetEnvironmentVariable("MVM_EXPORT_SPP",originalSpp);
  }
 }
}
