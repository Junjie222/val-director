using System.Windows.Media.Media3D;
namespace ValorantMvm;
public static class CameraNavigation
{
 public static double SceneStep(Rect3D bounds)=>Math.Clamp(Diameter(bounds)*.04,.1,5000);
 static double Diameter(Rect3D bounds)=>Math.Sqrt(bounds.SizeX*bounds.SizeX+bounds.SizeY*bounds.SizeY+bounds.SizeZ*bounds.SizeZ);
 public static CameraPose Frame(Rect3D bounds,double fov=60,double aspect=16d/9,double lateralFraction=0)
 {
  if(bounds.IsEmpty||!double.IsFinite(aspect)||aspect<=0)throw new InvalidDataException("A finite scene bounding box is required.");
  var center=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);
  var radius=Math.Max(10,Diameter(bounds)/2);var horizontal=fov*Math.PI/360;var vertical=Math.Atan(Math.Tan(horizontal)/aspect);var distance=radius/Math.Sin(Math.Min(horizontal,vertical))*1.15;
  var eye=new Point3D(center.X+lateralFraction*radius,center.Y-distance,center.Z+radius*.12);var delta=center-eye;
  var pose=new CameraPose(eye.X,eye.Y,eye.Z,Math.Atan2(delta.X,delta.Y)*180/Math.PI,Math.Atan2(delta.Z,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y))*180/Math.PI,0,fov);CameraMath.ValidatePose(pose);return pose;
 }
 public static CameraPose Move(CameraPose pose,double forward,double right,double up,double step)
 {
  var basis=NativeStage.CameraBasis(pose);var side=Vector3D.CrossProduct(basis.Forward,basis.Up);var movement=(basis.Forward*forward+side*right+new Vector3D(0,0,up))*step;
  var result=pose with{X=pose.X+movement.X,Y=pose.Y+movement.Y,Z=pose.Z+movement.Z};CameraMath.ValidatePose(result);return result;
 }
 public static CameraPose Look(CameraPose pose,double dx,double dy)
 {
  var result=pose with{Yaw=CameraMath.Wrap(pose.Yaw+dx*.2),Pitch=Math.Clamp(pose.Pitch-dy*.2,-89.9,89.9)};CameraMath.ValidatePose(result);return result;
 }
 public static CameraPose Lens(CameraPose pose,double fov)
 {var result=pose with{Fov=Math.Clamp(fov,.01,179.99)};CameraMath.ValidatePose(result);return result;}
}
