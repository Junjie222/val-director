using System.Windows.Media.Media3D;
namespace ValorantMvm;
static class NativeStageVerification
{
 public static void Run(CameraShot shot,Action<bool,string> check)
 {
  var north=NativeStage.CameraBasis(new(0,0,180,0,0,0,90));
  check((north.Forward-new Vector3D(0,1,0)).Length<1e-12&&(north.Up-new Vector3D(0,0,1)).Length<1e-12,"Original native stage maps yaw zero to +Y and up to +Z");
  var east=NativeStage.CameraBasis(new(0,0,180,90,0,0,90));check((east.Forward-new Vector3D(1,0,0)).Length<1e-12,"Original native stage yaw 90 looks along +X");
  var tilted=NativeStage.CameraBasis(new(0,0,180,35,90,70,90));check(Math.Abs(tilted.Forward.Length-1)<1e-12&&Math.Abs(tilted.Up.Length-1)<1e-12&&Math.Abs(Vector3D.DotProduct(tilted.Forward,tilted.Up))<1e-12,"Native camera basis remains finite and orthogonal at pitch/roll extremes");
  var stage=new NativeStage(shot);stage.SetTime(0);var first=stage.RenderFrame(640,360);stage.SetTime(2500);var middle=stage.RenderFrame(640,360);
  var firstPixels=new byte[640*300*4];var middlePixels=new byte[firstPixels.Length];first.CopyPixels(new System.Windows.Int32Rect(0,32,640,300),firstPixels,640*4,0);middle.CopyPixels(new System.Windows.Int32Rect(0,32,640,300),middlePixels,640*4,0);
  check(!firstPixels.SequenceEqual(middlePixels),"Actual native 3D viewport pixels change along the authored path, excluding text overlays");
  var nonSky=0;for(var i=0;i<firstPixels.Length;i+=4)if(firstPixels[i]!=0xd0||firstPixels[i+1]!=0xcb||firstPixels[i+2]!=0xbf)nonSky++;
  check(nonSky>10000,"Native frame contains rendered original geometry, beyond the sky background");
 }
}
