using System.Numerics;
namespace ValorantMvm;

// Third-person helper bones that carry part of a parent bone's twist so shoulders, elbows, forearms and hips do not
// collapse into a hard candy-wrapper crease when aim or handling clips rotate them. The shares follow the recovered
// TP_Core_AnimGraph_post helper setup (ValEngine bot_pose.cpp): elbow twist bones follow the hand, shoulder and hip
// helper bones follow their parent joint with the wraps the source graph uses.
sealed partial class RecordedPlayers
{
 internal readonly record struct TwistBinding(int Bone,int Driver,int DriverParent,int OrderIndex,float Share,Quaternion BindRotation);

 static readonly (string Bone,string Driver,float Share)[] twistRules=
 [
  ("L_Elbow_Twst3","L_Hand",.7f),("L_Elbow_Twst2","L_Hand",.3f),
  ("R_Elbow_Twst3","R_Hand",.7f),("R_Elbow_Twst2","R_Hand",.3f),
  ("L_Shoulder_Twst3","L_Shoulder",-.4f),("L_Shoulder_Twst1","L_Shoulder",-.9f),
  ("R_Shoulder_Twst3","R_Shoulder",-.4f),("R_Shoulder_Twst1","R_Shoulder",-.9f),
  ("R_Hip_Twst3","R_Hip",-.3f),("R_Hip_Twst1","R_Hip",-1f),
  ("L_Hip_Twst3","L_Hip",-.3f),("L_Hip_Twst1","L_Hip",-1f)
 ];

 static (TwistBinding[] Bindings,int[] Order) BuildTwists(string[] names,int[] parents,Trs[] bind)
 {
  var found=new List<TwistBinding>();
  foreach(var (bone,driver,share) in twistRules)
  {
   var boneIndex=Array.IndexOf(names,bone);var driverIndex=Array.IndexOf(names,driver);
   if(boneIndex<0||driverIndex<0||parents[boneIndex]<0||parents[driverIndex]<0)continue;
   found.Add(new(boneIndex,driverIndex,parents[driverIndex],-1,share,bind[driverIndex].Rotation));
  }
  if(found.Count==0)return([],[]);
  var affected=new bool[names.Length];foreach(var twist in found)affected[twist.Bone]=true;
  bool changed;do{
   changed=false;
   for(var i=0;i<names.Length;i++)if(!affected[i]&&parents[i]>=0&&affected[parents[i]]){affected[i]=true;changed=true;}
  }while(changed);
  var order=new List<int>();var added=new bool[names.Length];
  void Add(int bone){if(added[bone])return;added[bone]=true;var parent=parents[bone];if(parent>=0&&affected[parent])Add(parent);order.Add(bone);}
  foreach(var twist in found)Add(twist.Bone);
  for(var i=0;i<names.Length;i++)if(affected[i])Add(i);
  var orderIndex=new Dictionary<int,int>(order.Count);for(var i=0;i<order.Count;i++)orderIndex[order[i]]=i;
  for(var i=0;i<found.Count;i++)found[i]=found[i] with{OrderIndex=orderIndex[found[i].Bone]};
  return(found.ToArray(),order.ToArray());
 }

 // Rotation angle to add around the bone's local X from the driver's local rotation relative to its bind.
 internal static float TwistAngle(Quaternion driverBind,Quaternion driverPose,float share)
 {
  var delta=Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(driverPose))*Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(driverBind))));
  var angle=MathF.IEEERemainder(2f*MathF.Atan2(delta.X,delta.W),2f*MathF.PI);
  return angle*share;
 }

 // Applied after pose blending and hand IK so the helper bones follow the final joints. Twist helpers are leaves or
 // parents of small helper chains; the affected local poses are preserved and only their globals are rebuilt.
 static void ApplyTwists(Rig rig,Matrix4x4[] local,Matrix4x4[] global)
 {
  if(rig.Twists.Length==0||rig.TwistOrder.Length==0)return;
  Span<float> angles=rig.Twists.Length<=64?stackalloc float[rig.Twists.Length]:new float[rig.Twists.Length];
  for(var i=0;i<rig.Twists.Length;i++)
  {
   var twist=rig.Twists[i];
   if(!Matrix4x4.Invert(global[twist.DriverParent],out var inverseDriverParent))return;
   if(!Matrix4x4.Decompose(global[twist.Driver]*inverseDriverParent,out _,out var posed,out _))return;
   var angle=TwistAngle(twist.BindRotation,posed,twist.Share);
   if(!float.IsFinite(angle))return;
   angles[i]=angle;
  }
  for(var i=0;i<rig.Twists.Length;i++)
  {
   var twist=rig.Twists[i];var bind=rig.Bind[twist.Bone];
   local[twist.Bone]=Matrix4x4.CreateScale(bind.Scale)
    *Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitX,angles[i]))
    *Matrix4x4.CreateFromQuaternion(bind.Rotation)
    *Matrix4x4.CreateTranslation(bind.Translation);
  }
  for(var i=0;i<rig.TwistOrder.Length;i++)
  {
   var bone=rig.TwistOrder[i];var parent=rig.Parents[bone];
   global[bone]=parent<0?local[bone]:local[bone]*global[parent];
  }
 }
}
