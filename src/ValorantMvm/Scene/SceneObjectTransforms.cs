using System.Windows.Media.Media3D;
namespace ValorantMvm;

static class SceneObjectTransforms
{
 // Compose around the recovered local mesh axes, preserving the existing roll / -pitch / yaw convention.
 // Decomposing the rotation alone avoids mixing the object's nonuniform scale or world position into its pivot.
 internal static (double Yaw,double Pitch,double Roll) RotateLocal(double yaw,double pitch,double roll,Vector3D axis,double degrees)
 {
  var rotation=Matrix3D.Identity;rotation.Rotate(new Quaternion(new Vector3D(1,0,0),roll));rotation.Rotate(new Quaternion(new Vector3D(0,1,0),-pitch));rotation.Rotate(new Quaternion(new Vector3D(0,0,1),yaw));
  var result=Matrix3D.Identity;result.Rotate(new Quaternion(axis,degrees));result.Append(rotation);
  var horizontal=Math.Sqrt(result.M11*result.M11+result.M12*result.M12);
  var p=Math.Atan2(result.M13,horizontal)*180/Math.PI;
  var y=horizontal>1e-10?Math.Atan2(result.M12,result.M11)*180/Math.PI:0;
  var r=(horizontal>1e-10?Math.Atan2(result.M23,result.M33):Math.Atan2(-result.M32,result.M22))*180/Math.PI;
  return(Wrap(y),Wrap(p),Wrap(r));
 }
 static double Wrap(double angle)=>(angle+540)%360-180;
 internal static Vector3D? PlanePoint(Point3D eye,Vector3D ray,Point3D centre,Vector3D normal)
 {
  var denominator=Vector3D.DotProduct(ray,normal);if(Math.Abs(denominator)<.03)return null;
  var distance=Vector3D.DotProduct(centre-eye,normal)/denominator;if(distance<=1)return null;
  var radial=eye+ray*distance-centre;if(radial.LengthSquared<1e-10)return null;radial.Normalize();return radial;
 }
 internal static double SignedAngle(Vector3D from,Vector3D to,Vector3D axis)=>Math.Atan2(Vector3D.DotProduct(Vector3D.CrossProduct(from,to),axis),Vector3D.DotProduct(from,to))*180/Math.PI;
}
