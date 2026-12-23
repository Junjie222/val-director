using Matrix4x4=System.Numerics.Matrix4x4;
using NVector3=System.Numerics.Vector3;
namespace ValorantMvm;

// The aiming point of a gun: the bone ScopeTarget of its folded sight or of its scope.
internal sealed partial class PovRigAnimation
{
 // Where it is in the plain aiming pose, seen from the eye: metres, x forward, y up, z sideways. Null for a gun without one.
 NVector3? AimedSight(Rig arm,Trs[] armLocal,Rig gun,Trs[] gunLocal,Clip? gunBasis,Clip? coreBasis,SightModel? sight)
 {
  var armPose=World(arm,armLocal);var eye=Inverse(Bone(arm,armPose,"Camera"));var gunPose=World(gun,gunLocal);Matrix4x4 Held(Rig rig,Clip? basis)=>Inverse(Bone(rig,Pose(rig,basis,basis,0),"Root"))*Bone(arm,armPose,"R_WeaponPoint")*eye;
  var place=gun.AttachBone is { } bone?(gun.PrimaryComponent is null?Matrix4x4.Identity:Inverse(Bone(gun,World(gun,gun.Bind),"Root")))*gun.AttachSocket*Bone(arm,armPose,bone)*eye:Held(gun,gunBasis);
  var core=gun.CoreRig is null?null:Pose(gun.CoreRig,coreBasis,coreBasis,0);var corePlace=gun.CoreRig is null?Matrix4x4.Identity:Held(gun.CoreRig,coreBasis);
  return SightPoint(gun,name=>Array.IndexOf(gun.Names,name) is>=0 and var i?gunPose[i]*place:core is not null&&Array.IndexOf(gun.CoreRig!.Names,name) is>=0 and var k?core[k]*corePlace:null,sight);
 }
 // socket: where a bone of the gun is, or null where it has no such bone.
 NVector3? SightPoint(Rig gun,Func<string,Matrix4x4?> socket,SightModel? sight)
 {
  if(sight is not null&&Array.IndexOf(sight.Rig.Names,AimView.SightBone) is>=0 and var eye&&socket(sight.Socket) is { } mount)return NVector3.Transform(NVector3.Zero,World(sight.Rig,Absolute(sight.Rig,sight.Idle))[eye]*mount);
  foreach(var child in gun.Attachments)
  {
   if(child.ToArms||Array.IndexOf(child.Rig.Names,AimView.SightBone) is not(>=0 and var bone)||socket(child.Socket) is not { } seat)continue;
   var pose=World(child.Rig,child.Rig.Bind);return NVector3.Transform(NVector3.Zero,pose[bone]*Inverse(Seat(child,pose))*child.SocketTransform*seat);
  }
  return null;
 }
}
