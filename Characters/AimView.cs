using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What a player sees in first person while aiming a gun. Most guns fold a small sight open and stay in view; its bone ScopeTarget is
// the point the eye looks through. A gun with a real scope is out of the way towards the end of the aim: the picture is then the zoomed
// view inside a dark ring.
internal static class AimView
{
 internal const string SightBone="ScopeTarget";
 // How far the zoom has come (0 to 1) when the scope picture takes the place of the gun, for the guns whose classes have one. Every other gun
 // with a zoom keeps its folded sight.
 internal static double? ScopeFrom(string? gun)=>gun switch{"Boltsniper" or HavenChamber.TourDeForce=>.85,"BattleRifle" or "Leversniper" or "DoubleSniper"=>.75,_=>null};
 internal static bool IsScoped(string? gun)=>ScopeFrom(gun) is not null;
 // prepared: what the gun's own class says, from the prepared library.
 internal static bool Scoped(string? gun,double ads,double? prepared=null)=>(prepared??ScopeFrom(gun)) is { } from&&ads>=from;
 // True where the first-person picture of this frame is a scope picture.
 internal static bool Scoped(ReplayFrame frame)=>frame.FirstPersonWeapon&&GeneralPovWeapon.PoseInfo(frame)?.Aim is {GunHidden:true};
 // Sight: the point of the sight in the picture's own space, centimetres (x forward, y sideways, z up). Basis: where the sight line comes from.
 internal sealed record Line(Point3D? Sight,bool GunHidden,string Basis)
 {
  // How far the sight is from the middle of a picture with this lens, as a part of the picture's width.
  internal double? Off(double fov)=>Sight is {X:>0} p?Math.Sqrt(p.Y*p.Y+p.Z*p.Z)/p.X/Math.Tan(Math.Clamp(fov,1,175)*Math.PI/360)/2:null;
 }
 // Moves arms and gun so that a point of the gun (metres, x forward, y up, z sideways) comes to the middle of the picture in step with the aim.
 internal static System.Numerics.Matrix4x4 Onto(System.Numerics.Vector3 sight,double ads)=>System.Numerics.Matrix4x4.CreateTranslation(0,-sight.Y*(float)ads,-sight.Z*(float)ads);
 // ---- the scope picture
 internal const double RingDistance=20,RingRadius=.45;// radius: part of a 16:9 picture's height
 static readonly Material rim=Plain(26,27,29),dark=Plain(3,3,4);static Material Plain(byte r,byte g,byte b){var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();var material=new DiffuseMaterial(brush);material.Freeze();return material;}
 // How wide the open middle of a scope is at RingDistance, for a lens of this many horizontal degrees.
 internal static double OpenRadius(double fov)=>RingDistance*Math.Tan(Math.Clamp(fov,1,175)*Math.PI/360)*2*RingRadius*9/16;
 // The plain stand-in where the game's own picture is not prepared: a dark ring around the zoomed view and nothing over it, for a lens of this many horizontal degrees. It reaches past every picture shape.
 // surround: false for a gun whose scope has no housing in the game (Chamber's rifle, a hologram): only the thin ring.
 internal static Model3DGroup Ring(double fov,bool surround=true)
 {
  var radius=OpenRadius(fov);var model=new Model3DGroup();const int parts=128;
  void Band(double from,double to,Material colour)
  {
   var mesh=new MeshGeometry3D();
   for(var i=0;i<=parts;i++){var (s,c)=Math.SinCos(i*Math.PI*2/parts);foreach(var r in new[]{from,to}){mesh.Positions.Add(new(RingDistance,c*r,s*r));mesh.Normals.Add(new(-1,0,0));mesh.TextureCoordinates.Add(new(0,0));}}
   for(var i=0;i<parts;i++)foreach(var n in new[]{0,2,1,1,2,3})mesh.TriangleIndices.Add(i*2+n);
   mesh.Freeze();var part=new GeometryModel3D(mesh,colour){BackMaterial=colour};part.Freeze();model.Children.Add(part);
  }
  Band(radius,radius*(surround?1.02:1.008),rim);if(surround)Band(radius*1.02,radius*40,dark);model.Freeze();return model;
 }
 // ---- what covers the middle of the picture
 internal sealed record Cover(int Rays,int Covered,double? NearestCm);
 internal static bool SeeThrough(Material material)=>NativeCosmeticMaterials.TryGet(material,out var native)&&native is not null&&(native.BlendMode>=2||native.Opacity<1)||SourceMeleeMaterials.TryGet(material,out var melee)&&melee is {Blend:true}||material is DiffuseMaterial{Color.A:<255} or DiffuseMaterial{Brush:SolidColorBrush{Color.A:<255}};
 // Nine rays through the middle, one hundredth of the picture's width apart: how many hit something that is not see-through.
 internal static Cover Middle(Model3DGroup model,double fov)
 {
  var side=Math.Tan(Math.Clamp(fov,1,175)*Math.PI/360)*.02;var covered=0;double? nearest=null;
  var parts=model.Children.OfType<GeometryModel3D>().Where(p=>p.Geometry is MeshGeometry3D&&!SeeThrough(p.Material)).Select(p=>(Mesh:(MeshGeometry3D)p.Geometry,At:p.Transform?.Value??Matrix3D.Identity)).Select(p=>(Points:p.At.IsIdentity?p.Mesh.Positions.ToArray():p.Mesh.Positions.Select(q=>p.At.Transform(q)).ToArray(),Index:p.Mesh.TriangleIndices.ToArray())).ToArray();
  var outer=model.Transform?.Value??Matrix3D.Identity;if(!outer.IsIdentity)foreach(var p in parts)outer.Transform(p.Points);
  for(var row=-1;row<=1;row++)for(var column=-1;column<=1;column++)
  {
   var ray=new Vector3D(1,column*side,row*side);double? hit=null;
   foreach(var (points,index) in parts)for(var i=0;i+2<index.Length;i+=3)if(Distance(ray,points[index[i]],points[index[i+1]],points[index[i+2]]) is { } d&&!(hit<=d))hit=d;
   if(hit is null)continue;covered++;if(!(nearest<=hit))nearest=hit;
  }
  return new(9,covered,nearest is { } n?Math.Round(n,2):null);
 }
 static double? Distance(Vector3D ray,Point3D a,Point3D b,Point3D c)
 {
  var e1=b-a;var e2=c-a;var h=Vector3D.CrossProduct(ray,e2);var det=Vector3D.DotProduct(e1,h);if(Math.Abs(det)<1e-12)return null;var s=new Vector3D(-a.X,-a.Y,-a.Z);
  var u=Vector3D.DotProduct(s,h)/det;if(u<0||u>1)return null;var q=Vector3D.CrossProduct(s,e1);var v=Vector3D.DotProduct(ray,q)/det;if(v<0||u+v>1)return null;var d=Vector3D.DotProduct(e2,q)/det;return d>0?d:null;
 }
}
