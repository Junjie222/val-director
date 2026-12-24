using System.Text.Json;
using Matrix4x4=System.Numerics.Matrix4x4;
using NVector3=System.Numerics.Vector3;
namespace ValorantMvm;

// The aiming point of a gun: the bone ScopeTarget of its folded sight or of its scope.
internal sealed partial class PovRigAnimation
{
 // The game's own scope picture of each gun that has one, read when it is first looked through.
 readonly Dictionary<string,(JsonElement Gun,string Root)> scopeRows=new(StringComparer.Ordinal);readonly Dictionary<string,ScopePicture?> scopeCards=new(StringComparer.Ordinal);
 internal bool HasScopePictures=>scopeRows.Values.Any(r=>r.Gun.TryGetProperty("scope_picture",out _));
 ScopePicture? ScopeCard(string code)=>scopeCards.TryGetValue(code,out var known)?known:scopeCards[code]=scopeRows.TryGetValue(code,out var row)?ScopePicture.Read(code,row.Gun,row.Root):null;
 // Where it is in the plain aiming pose, seen from the eye: metres, x forward, y up, z sideways. Null for a gun without one.
 NVector3? AimedSight(Rig arm,Trs[] armLocal,Rig gun,Trs[] gunLocal,Clip? gunBasis,Clip? coreBasis,SightModel? sight)
 {
  var armPose=World(arm,armLocal);var eye=Inverse(Bone(arm,armPose,"Camera"));var gunPose=World(gun,gunLocal);Matrix4x4 Held(Rig rig,Clip? basis)=>Inverse(Bone(rig,Pose(rig,basis,basis,0),"Root"))*Bone(arm,armPose,"R_WeaponPoint")*eye;
  var place=gun.AttachBone is { } bone?(gun.PrimaryComponent is null?Matrix4x4.Identity:Inverse(Bone(gun,World(gun,gun.Bind),"Root")))*gun.AttachSocket*Bone(arm,armPose,bone)*eye:Held(gun,gunBasis);
  var core=gun.CoreRig is null?null:Pose(gun.CoreRig,coreBasis,coreBasis,0);var corePlace=gun.CoreRig is null?Matrix4x4.Identity:Held(gun.CoreRig,coreBasis);
  return SightPoint(gun,name=>Array.IndexOf(gun.Names,name) is>=0 and var i?gunPose[i]*place:core is not null&&Array.IndexOf(gun.CoreRig!.Names,name) is>=0 and var k?core[k]*corePlace:null,sight);
 }
 // The aiming point a prepared gun of an ability names itself: a bone of it and the place on that bone, in centimetres of the game.
 internal static (string Bone,NVector3 Point)? OwnSight(JsonElement rig)=>rig.TryGetProperty("sight",out var s)&&s.ValueKind==JsonValueKind.Object&&s.TryGetProperty("bone",out var bone)&&bone.ValueKind==JsonValueKind.String&&s.TryGetProperty("translation_ue_cm",out var at)&&at.ValueKind==JsonValueKind.Array&&at.GetArrayLength()==3
  ?(bone.GetString()!,new NVector3(at[0].GetSingle(),at[2].GetSingle(),at[1].GetSingle())*.01f):null;
 // socket: where a bone of the gun is, or null where it has no such bone.
 NVector3? SightPoint(Rig gun,Func<string,Matrix4x4?> socket,SightModel? sight)
 {
  if(gun.Sight is { } own&&socket(own.Bone) is { } seated)return NVector3.Transform(own.Point,seated);
  if(sight is not null&&Array.IndexOf(sight.Rig.Names,AimView.SightBone) is>=0 and var eye&&socket(sight.Socket) is { } mount)return NVector3.Transform(NVector3.Zero,World(sight.Rig,Absolute(sight.Rig,sight.Idle))[eye]*mount);
  foreach(var child in gun.Attachments)
  {
   if(child.ToArms||Array.IndexOf(child.Rig.Names,AimView.SightBone) is not(>=0 and var bone)||socket(child.Socket) is not { } seat)continue;
   var pose=World(child.Rig,child.Rig.Bind);return NVector3.Transform(NVector3.Zero,pose[bone]*Inverse(Seat(child,pose))*child.SocketTransform*seat);
  }
  return null;
 }
}
