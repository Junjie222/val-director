using System.Windows.Media.Imaging;
using System.Windows.Media;
namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static byte[] ReadPixels(string file)
 {
  using var f=File.OpenRead(file);var image=BitmapDecoder.Create(f,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];BitmapSource b=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;
 }
 static async Task ExportEntryChecks(StudioWindow w,string root)
 {
  w.SelectTab(1);w.SeekTo(462000);var camera=w.Current!.Camera;w.SelectTab(0);w.SetFreePoseForChecks(camera);w.SeekTo(462000);var basis=NativeStage.CameraBasis(camera);
  var lamp=new SceneObject{Name="Export key",X=camera.X,Y=camera.Y,Z=camera.Z+50,Intensity=50,RangeCm=2000,Red=.2,Green=.5,Blue=1};
  var prop=new SceneObject{Name="Export Spike",Kind="prop",Asset="native:spike",X=camera.X+basis.Forward.X*240,Y=camera.Y+basis.Forward.Y*240,Z=camera.Z-90};
  RenderSettings.Video=false;RenderSettings.Format=ExportFormat.Png8;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.Passes=new();RenderSettings.CustomFrameRate="2";RenderSettings.Quality=0;
  w.Editor.Capture(462000,camera,0);w.Editor.Capture(462500,camera,0);var evidence=new List<object>();
  foreach(var path in new[]{"still","campath","legacy-pov"})
  {
   var captures=new List<(string Path,byte[] Pixels)>();
   foreach(var variant in new[]{"empty","light","prop"})
   {
    w.SetCompositionForChecks(new CompositionSettings{Objects=variant=="empty"?[]:variant=="light"?[lamp]:[prop]});RenderSettings.OutputFolder=Path.Combine(root,"entrypoints",path,variant);w.SeekTo(462000);
    string? output;
    if(path=="still"){await w.RenderStillAsync(false);output=w.LastRenderPath;}
    else output=path=="campath"?await w.RenderCampathAsync():await w.RenderPovAsync(462000,462500,false);
    Check(output is not null&&(path=="still"?File.Exists(output):Directory.Exists(output)),path+" "+variant+" exports through the real Studio command: "+w.StatusText);w.ProgressOverlay.Hide();
    var image=path=="still"?output!:Directory.GetFiles(output!,"frame-*.png").Order().First();captures.Add((image,ReadPixels(image)));
    if(path!="still")
    {
     var proof=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(output!,"proof.json")))!;
     Check(proof["Complete"]?.GetValue<bool>()==true&&(variant=="empty"||proof["SceneObjects"] is System.Text.Json.Nodes.JsonArray{Count:1}),path+" "+variant+" proof records completed output and authored object");
    }
   }
   var light=Changed(captures[0].Pixels,captures[1].Pixels);var geometry=Changed(captures[0].Pixels,captures[2].Pixels);
   evidence.Add(new{Entry=path,LightChangedPixels=light,PropChangedPixels=geometry,Frames=captures.Select(c=>new{c.Path,Sha256=ProjectSession.Hash(c.Path)}).ToArray()});stats["ObjectExportEntries"]=evidence;
   Check(light>200&&geometry>50,path+" output contains independently measured native prop geometry and authored light");
  }
  w.SetCompositionForChecks(new CompositionSettings{Objects=[]});w.SceneKeys.Put([("look.exposure",[1.7])],462000);w.SeekTo(462000);
  RenderSettings.OutputFolder=Path.Combine(root,"entrypoints","keyed-still");RenderSettings.Passes=new();await w.RenderStillAsync(false);var keyed=ReadPixels(w.LastRenderPath!);
  RenderSettings.Passes=new RenderPassSettings().With(RenderLayer.World,RenderPass.Matte,true);await w.RenderStillAsync(false);var keyedPass=ReadPixels(w.LastRenderPath!);
  Check(keyed.SequenceEqual(keyedPass),"The real keyed still keeps the sampled look when render-pass sidecars are selected");w.ProgressOverlay.Hide();RenderSettings.Passes=new();w.SceneKeys.RemoveAll();
  w.SetCompositionForChecks(new CompositionSettings{Objects=[]});w.ObjectPanel.ProjectChanged();
 }
}
