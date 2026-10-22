using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static void Save(byte[] p,int w,int h,string path){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,p,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var f=new FileStream(path,FileMode.CreateNew);e.Save(f);}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static async Task RenderChecks(string root)
 {
  if(Environment.GetEnvironmentVariable("MVM_OBJECTS_CPU_ONLY")=="1")return;
  var store=new CineProjectStore(Path.Combine(root,"projects"),Path.Combine(root,"recent.json"));Keybinds.StorageFolder=Path.Combine(root,"keys");LookPresets.Folder=Path.Combine(root,"presets");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Object render",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("GPU studio not ready");w.SelectTab(1);w.SeekTo(462000);await Task.Delay(200);var frame=w.Current!;var c=frame.Camera;
   var night=new CompositionSettings{CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.15,BakedBounce=.04,ExposureEv=-1,CustomFog=true,FogEnabled=false,AdaptiveSampling=false};var lamp=new SceneObject{Name="Key",X=c.X,Y=c.Y,Z=c.Z+50,Intensity=50,RangeCm=2000,Red=.2,Green=.5,Blue=1};
   const int width=640,height=360;async Task<byte[]> Raster(CompositionSettings v)=>await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,false,null,v);async Task<byte[]> Trace(CompositionSettings v)=>await w.Gpu.CapturePathTracedFrameAsync(frame,width,height,16,null,false,v);
   var off=await Raster(night);var on=await Raster(night with{Objects=[lamp]});Save(off,width,height,Path.Combine(root,"raster-off.png"));Save(on,width,height,Path.Combine(root,"raster-light.png"));if(Changed(off,on)<200)throw new InvalidOperationException("Authored light did not contribute to raster surfaces.");
   var tracedOff=await Trace(night);var tracedOn=await Trace(night with{Objects=[lamp]});Save(tracedOff,width,height,Path.Combine(root,"traced-off.png"));Save(tracedOn,width,height,Path.Combine(root,"traced-light.png"));if(Changed(tracedOff,tracedOn)<200)throw new InvalidOperationException("Authored light did not contribute to traced surfaces.");
  }
  finally{w.Close();}
 }
}
