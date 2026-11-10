using System.Numerics;
using System.Runtime.CompilerServices;
namespace ValorantMvm;

// Source-backed hand target stage from TP_Core_AnimGraph_v2. Runtime montage Alpha is
// not recorded; callers restrict the enabled native Luger defaults to normal held poses.
internal static class RecordedHandIk
{
 const float Epsilon=1e-6f;
 // Native AnimGraphNode_TwoBoneIK_3 / _2, not a weapon-specific grip translation.
 const float StartStretchRatio=.98f,MaxStretchScale=1.1f;
 sealed record Arm(int Upper,int Lower,int Hand,int Effector,int Pole,int[] Nodes,int[] ParentNodes);
 sealed record Chains(Arm? Right,Arm? Left);
 static readonly ConditionalWeakTable<string[],Chains> chains=new();
 internal static bool Eligible(string weapon,bool dead,bool hidden,bool action)=>weapon=="Luger"&&!dead&&!hidden&&!action;
 internal static int Apply(string[] names,int[] parents,Matrix4x4[] global)
 {
  if(names.Length!=parents.Length||names.Length!=global.Length)return 0;
  var plan=chains.GetValue(names,n=>new(Build("R",n,parents,"R_Weapon_HandTarget"),Build("L",n,parents,"L_Weapon_HandOffset")));
  return(Solve(plan.Right,global)?1:0)+(Solve(plan.Left,global)?1:0);
 }
 // The left arm solved to a given hand frame (the support hand's place on a held gun) instead of the rig's own effector bone. A target
 // more than `reachLimit` from where the body clip has the hand is left alone: the clip means the hand to be off the gun there.
 internal static bool LeftOnGunOff=>Environment.GetEnvironmentVariable("MVM_TP_LEFT_HAND_OFF")=="1";
 internal static bool ApplyLeft(string[] names,int[] parents,Matrix4x4[] global,Matrix4x4 target,float reachLimit=.45f)
 {
  if(names.Length!=parents.Length||names.Length!=global.Length||!Finite(target))return false;
  var plan=chains.GetValue(names,n=>new(Build("R",n,parents,"R_Weapon_HandTarget"),Build("L",n,parents,"L_Weapon_HandOffset")));
  if(plan.Left is not { } left||Vector3.Distance(global[left.Hand].Translation,target.Translation)>reachLimit)return false;
  return Solve(left,global,target);
 }
 static Arm? Build(string side,string[] names,int[] parents,string effector)
 {
  var upper=Array.IndexOf(names,side+"_Shoulder");var lower=Array.IndexOf(names,side+"_Elbow");var hand=Array.IndexOf(names,side+"_Hand");var target=Array.IndexOf(names,effector);var pole=Array.IndexOf(names,side+"_Hand_IKpv_IUE");
  if(upper<0||lower<0||hand<0||target<0||pole<0||parents[lower]!=upper||parents[hand]!=lower)return null;
  var nodes=new List<int>{upper};var parentNodes=new List<int>{-1};
  for(var at=0;at<nodes.Count;at++)for(var child=0;child<parents.Length;child++)if(parents[child]==nodes[at])
  {if(nodes.Contains(child))return null;nodes.Add(child);parentNodes.Add(at);}
  // Native targets live on the independent MasterWeapon branch. A malformed rig must
  // never drag its weapon or effector along while solving the arm.
  if(nodes.Contains(target)||nodes.Contains(pole)||nodes.Count>512)return null;
  return new(upper,lower,hand,target,pole,nodes.ToArray(),parentNodes.ToArray());
 }
 static bool Solve(Arm? arm,Matrix4x4[] global,Matrix4x4? target=null)
 {
  if(arm is null)return false;
  var upper=global[arm.Upper];var lower=global[arm.Lower];var hand=global[arm.Hand];var effector=target??global[arm.Effector];
  var root=upper.Translation;var elbow=lower.Translation;var end=hand.Translation;var goal=effector.Translation;var pole=global[arm.Pole].Translation;
  if(!Finite(upper)||!Finite(lower)||!Finite(hand)||!Finite(effector)||!Finite(global[arm.Pole]))return false;
  var upperLength=Vector3.Distance(root,elbow);var lowerLength=Vector3.Distance(elbow,end);var toTarget=goal-root;var distance=toTarget.Length();
  if(upperLength<Epsilon||lowerLength<Epsilon||distance<Epsilon)return false;
  var direction=toTarget/distance;var reach=upperLength+lowerLength;
  var stretch=1+(MaxStretchScale-1)*Math.Clamp((distance/reach-StartStretchRatio)/(MaxStretchScale-StartStretchRatio),0,1);
  upperLength*=stretch;lowerLength*=stretch;
  var solvedDistance=Math.Clamp(distance,MathF.Abs(upperLength-lowerLength)+Epsilon,upperLength+lowerLength);
  var bend=pole-root; bend-=direction*Vector3.Dot(bend,direction);
  if(bend.LengthSquared()<Epsilon*Epsilon){bend=elbow-root;bend-=direction*Vector3.Dot(bend,direction);}
  if(bend.LengthSquared()<Epsilon*Epsilon)bend=Vector3.Cross(direction,MathF.Abs(direction.X)<.8f?Vector3.UnitX:Vector3.UnitY);
  bend=Vector3.Normalize(bend);
  var along=(upperLength*upperLength+solvedDistance*solvedDistance-lowerLength*lowerLength)/(2*solvedDistance);
  var perpendicular=MathF.Sqrt(MathF.Max(0,upperLength*upperLength-along*along));
  var newElbow=root+direction*along+bend*perpendicular;var newEnd=root+direction*solvedDistance;
  var newUpper=Turn(upper,elbow-root,newElbow-root,root);var newLower=Turn(lower,end-elbow,newEnd-newElbow,newElbow);
  if(!Matrix4x4.Decompose(hand,out var handScale,out _,out _)||!Matrix4x4.Decompose(effector,out _,out var handRotation,out _))return false;
  var newHand=Matrix4x4.CreateScale(handScale)*Matrix4x4.CreateFromQuaternion(handRotation);newHand.Translation=newEnd;
  // Preserve the authored local transforms of fingers/twists; only the native three
  // control bones are overridden. Compute first, then publish atomically for this arm.
  Span<Matrix4x4> solved=stackalloc Matrix4x4[arm.Nodes.Length];
  for(var i=0;i<arm.Nodes.Length;i++)
  {
   var node=arm.Nodes[i];
   if(node==arm.Upper)solved[i]=newUpper;else if(node==arm.Lower)solved[i]=newLower;else if(node==arm.Hand)solved[i]=newHand;
   else{var parent=arm.ParentNodes[i];if(!Matrix4x4.Invert(global[arm.Nodes[parent]],out var inverse))return false;solved[i]=global[node]*inverse*solved[parent];}
   if(!Finite(solved[i]))return false;
  }
  for(var i=0;i<arm.Nodes.Length;i++)global[arm.Nodes[i]]=solved[i];return true;
 }
 static Matrix4x4 Turn(Matrix4x4 basis,Vector3 from,Vector3 to,Vector3 origin)
 {
  from=Vector3.Normalize(from);to=Vector3.Normalize(to);var dot=Math.Clamp(Vector3.Dot(from,to),-1,1);Quaternion rotation;
  if(dot<-1+Epsilon){var axis=Vector3.Normalize(Vector3.Cross(from,MathF.Abs(from.X)<.8f?Vector3.UnitX:Vector3.UnitY));rotation=new(axis,0);}
  else rotation=Quaternion.Normalize(new(Vector3.Cross(from,to),1+dot));
  basis.Translation=Vector3.Zero;basis*=Matrix4x4.CreateFromQuaternion(rotation);basis.Translation=origin;return basis;
 }
 static bool Finite(Matrix4x4 m)=>float.IsFinite(m.M11)&&float.IsFinite(m.M12)&&float.IsFinite(m.M13)&&float.IsFinite(m.M14)&&float.IsFinite(m.M21)&&float.IsFinite(m.M22)&&float.IsFinite(m.M23)&&float.IsFinite(m.M24)&&float.IsFinite(m.M31)&&float.IsFinite(m.M32)&&float.IsFinite(m.M33)&&float.IsFinite(m.M34)&&float.IsFinite(m.M41)&&float.IsFinite(m.M42)&&float.IsFinite(m.M43)&&float.IsFinite(m.M44);
}
